using System.Collections.Concurrent;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Boot and kernels of a node read by "boot-facts" (SSH key, read-only: no arming or audit): Health,
///     purge of old kernels, maintenance step before apt and prerequisite of "Upgrade to 9".
/// </summary>
internal interface INodeBootService
{
    /// <summary>
    ///     Node boot, kept for the time of the sante.boot.cache setting (one minute after a failure); fresh: read again without looking at the
    ///     cache.
    ///     No key, node not yet tried, old script or failed reading: the reason, never an exception. <paramref name="script" />:
    ///     version of the node script known to the caller (Health); a reading kept under another version is read again (script updated:
    ///     its new lines, the ZFS ARC, do not wait for the end of the cache).
    /// </summary>
    Task<(NodeBootFacts? Facts, LocalText? Error)> NodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct, bool fresh = false, int? script = null);

    /// <summary>Forgets the kept reading of a node (after a purge).</summary>
    void Forget(string datacenterId, string node);
}

internal sealed class NodeBootService(NodeSshService ssh, ISettingsService settings, TimeProvider time) : INodeBootService
{
    /// <summary>An unreadable node is read again at the earliest after this delay (not an SSH connection at each Health reading).</summary>
    private static readonly TimeSpan _ErrorRetry = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(string Datacenter, string Node), (DateTimeOffset Until, NodeBootFacts? Facts, LocalText? Error, int? Script)> _Cache = new();

    public async Task<(NodeBootFacts? Facts, LocalText? Error)> NodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct, bool fresh = false,
        int? script = null)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var now = time.GetUtcNow();
        if (_Cache.TryGetValue((datacenter.Id, node), out var hit) && DiskEncryptionService.UseCached(fresh, hit.Until, now) && (script is null || script == hit.Script))
            return (hit.Facts, hit.Error);
        var (facts, error) = await ReadAsync(ssh, datacenter, node, ct);
        var keep = error is null ? TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(BootSettings.CacheMinutes))) : _ErrorRetry;
        _Cache[(datacenter.Id, node)] = (now + keep, facts, error, script ?? hit.Script);
        return (facts, error);
    }

    public void Forget(string datacenterId, string node) => _Cache.TryRemove((datacenterId, node), out _);

    /// <summary>Reading of "boot-facts" on the node, without cache (maintenance, "Upgrade to 9"); failure: the reason.</summary>
    internal static async Task<(NodeBootFacts? Facts, LocalText? Error)> ReadAsync(NodeSshService ssh, DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return (null, LocalText.Format(() => Messages.NodeSsh_NoKey));
        // Never a first contact here: the host key is retained by "Try" (Integrations).
        if (!(await ssh.JoinedAsync(datacenter.Id, ct)).ContainsKey(node))
            return (null, LocalText.Format(() => Messages.NodeSsh_NotJoined, node));
        NodeSshRun run;
        try
        {
            run = await ssh.RunAsync(datacenter, node, NodeSshCommand.BootFacts, AppUser.System, static _ => Task.CompletedTask, ct);
        }
        catch (ApiException ex)
        {
            // Node address unreadable (inventory), refusal or cut of the connector: the reason, never an exception.
            return (null, (LocalText)ex.Message);
        }

        if (!run.Success)
            return (null, run.ErrorText ?? ((run.Error ?? run.Tail) is { } raw ? (LocalText)raw : LocalText.Format(() => Messages.Dist_Check_Unread)));
        return NodeBootRules.Parse(node, run.Output) is { } facts ? (facts, null) : (null, LocalText.Format(() => Messages.Dist_Check_Unread));
    }
}
