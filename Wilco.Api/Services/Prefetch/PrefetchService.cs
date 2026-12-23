using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services.Prefetch;

/// <summary>
///     Read-ahead of the next click: for each visible or hovered target (within the caller's scope), the reads of its page
///     (VM page: config, state, pending changes, firewall, agent if hovered; datacenter and node: inventory, cluster state,
///     HA, version, node state). Bounded (targets per page, reads at a time per datacenter), stopped when the page is left, never
///     a write, never a duplicate of a read in progress, nothing on a slow or unreachable datacenter.
/// </summary>
/// <summary>Read-ahead of the next click (see <see cref="PrefetchService" />).</summary>
public interface IPrefetchService
{
    /// <summary>Reads the pages of the targets ahead; returns the number of targets read.</summary>
    Task<int> RunAsync(PrefetchRequest request, CancellationToken ct);
}

internal sealed class PrefetchService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAccessContext access,
    PrefetchStore store,
    ISettingsService settings,
    PrefetchGates gates,
    ILogger<PrefetchService> logger) : IPrefetchService
{
    public async Task<int> RunAsync(PrefetchRequest request, CancellationToken ct)
    {
        if (store.Window <= TimeSpan.Zero)
            return 0;
        var scope = access.Scope(Capabilities.Infrastructure);
        var max = (int)Math.Max(1, settings.GetInteger(PerformanceSettings.PrefetchMaxItems));
        var targets = PrefetchRules.Bounded(request.Targets, max).Where(t => scope.TouchesDatacenter(t.DatacenterId) && !store.Skipped(t.DatacenterId)).ToList();
        var started = 0;
        await Task.WhenAll(targets.Select(async target =>
        {
            try
            {
                if (await WarmAsync(target, scope, request.Focus, ct))
                    Interlocked.Increment(ref started);
            }
            catch (Exception ex) when (ex is ApiException or OperationCanceledException or HttpRequestException)
            {
                logger.LogDebug("Lecture d'avance {Datacenter} abandonnée : {Message}", target.DatacenterId, ex.Message);
            }
        }));
        return started;
    }

    /// <summary>
    ///     Reads of the target, awaited to the end: each takes a slot of the "Read-aheads at a time per datacenter" bound
    ///     for the time of its response (never more reads in flight), and its real duration tells whether the datacenter is slow.
    /// </summary>
    private async Task<bool> WarmAsync(PrefetchTarget target, AccessScope scope, bool focus, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var datacenter = await inventory.GetDatacenterAsync(target.DatacenterId, ct);
        var gate = gates.For(datacenter.Id, (int)Math.Max(1, settings.GetInteger(PerformanceSettings.PrefetchPerDatacenter)));
        if (target.VmId is not { } vmId)
        {
            if (!scope.CoversDatacenter(datacenter.Id))
                return false;
            List<Task> datacenterReads = [Diagnostics.ProxmoxCallMeter.PrefetchAsync(() => GatedAsync(datacenter, gate, async () =>
            {
                await inventory.WarmAsync(datacenter, ct);
                return true;
            }, ct))];
            if (target.Node is { Length: > 0 } node && PrefetchRules.SafeSegment(node) && Warm(datacenter, $"nodes/{node}/status", gate, ct) is { } status)
                datacenterReads.Add(status);
            await Task.WhenAll(datacenterReads);
            return true;
        }

        // Number absent from the cached list: nothing to read ahead (never a forced reread of the whole datacenter for an unknown number).
        if (!(await inventory.GetGuestsAsync(datacenter, ct)).Any(g => g.VmId == vmId))
            return false;
        var context = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        if (!scope.CoversGuest(datacenter.Id, vmId, context.Guest.Pool))
            return false;
        ct.ThrowIfCancellationRequested();
        var reader = clients.CreateReader(datacenter);
        var paths = PrefetchRules.GuestPaths(context.Path, context.Guest.IsRunning, context.Guest.IsTemplate);
        var reads = paths.Select(path => Warm(datacenter, path, gate, ct, reader)).ToList();
        var config = reads[0];
        var options = paths.Count > 2 ? reads[2] : null;
        var follow = new List<Task>();
        if (options is not null)
            follow.Add(RulesIfEnabledAsync(datacenter, context.Path, options, gate, reader, ct));
        if (focus && context.Guest is { IsRunning: true, IsTemplate: false } && config is not null)
            follow.Add(AgentIfDeclaredAsync(datacenter, context, config, gate, reader, ct));
        await Task.WhenAll(reads.OfType<Task>().Concat(follow));
        return true;
    }

    /// <summary>Firewall rules read ahead only if its options say it is enabled (like the page).</summary>
    private async Task RulesIfEnabledAsync(DatacenterRecord datacenter, string path, Task<JsonElement> options, SemaphoreSlim gate, ProxmoxClient reader,
        CancellationToken ct)
    {
        var (enabled, _) = NetworkParsers.Options(await options);
        FirewallHints.Note(datacenter.Id, path, enabled);
        if (enabled && Warm(datacenter, PrefetchRules.FirewallRulesPath(path), gate, ct, reader) is { } rules)
            await rules;
    }

    /// <summary>Summary addresses (QEMU agent, interfaces of a container): only for the hovered page, and the agent only if it is declared.</summary>
    private async Task AgentIfDeclaredAsync(DatacenterRecord datacenter, GuestContext context, Task<JsonElement> config, SemaphoreSlim gate,
        ProxmoxClient reader, CancellationToken ct)
    {
        var raw = PveJson.TextMap(await config);
        if (!PrefetchRules.ReadsAgent(context.Guest.Type, GuestConfigParser.Parse(context.Guest.Type, raw).Agent))
            return;
        if (Warm(datacenter, PrefetchRules.AgentPath(context.Path, context.Guest.Type), gate, ct, reader) is { } agent)
            await agent;
    }

    private Task<JsonElement>? Warm(DatacenterRecord datacenter, string path, SemaphoreSlim gate, CancellationToken ct, ProxmoxClient? reader = null)
    {
        var client = reader ?? clients.CreateReader(datacenter);
        return store.WarmRead(datacenter.Id, path,
            () => Diagnostics.ProxmoxCallMeter.PrefetchAsync(() => GatedAsync(datacenter, gate, () => client.ReadRawAsync(path, CancellationToken.None), ct))).Read;
    }

    /// <summary>A read under the datacenter's bound: slot taken before sending, given back on response; datacenter suspended in the meantime: abandoned.</summary>
    private async Task<T> GatedAsync<T>(DatacenterRecord datacenter, SemaphoreSlim gate, Func<Task<T>> read, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (store.Skipped(datacenter.Id))
                throw new OperationCanceledException();
            var watch = Stopwatch.StartNew();
            try
            {
                return await read();
            }
            finally
            {
                NoteIfSlow(datacenter, watch);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Datacenter not read within the "slow" delay: no more read-ahead during the window.</summary>
    private void NoteIfSlow(DatacenterRecord datacenter, Stopwatch watch)
    {
        if (watch.Elapsed > SlowReads.Limit(settings))
        {
            store.NoteSlow(datacenter.Id);
            logger.LogInformation("Lecture d'avance suspendue sur {Datacenter} : lu en {Elapsed} ms", datacenter.Id,
                watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>Read-aheads at a time per datacenter (parameter "Read-aheads at a time per datacenter").</summary>
internal sealed class PrefetchGates
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Size, SemaphoreSlim Gate)> _Gates = new(StringComparer.Ordinal);

    public SemaphoreSlim For(string datacenterId, int size) =>
        _Gates.AddOrUpdate(datacenterId, _ => (size, new SemaphoreSlim(size, size)), (_, current) => current.Size == size ? current : (size, new SemaphoreSlim(size, size))).Gate;
}

/// <summary>Pure rules of read-ahead.</summary>
internal static class PrefetchRules
{
    /// <summary>A null target in the body ("{"targets":[null]}"): refused by the API rather than read.</summary>
    public static bool HasNullTarget(PrefetchRequest request) => request.Targets is null || request.Targets.Any(t => t is null);

    /// <summary>Targets without duplicates, hovered ones first in the order received, at most <paramref name="max" />.</summary>
    public static IReadOnlyList<PrefetchTarget> Bounded(IReadOnlyList<PrefetchTarget>? targets, int max) =>
        [.. (targets ?? []).Where(t => t is not null && !string.IsNullOrWhiteSpace(t.DatacenterId)).Distinct().Take(Math.Max(0, max))];

    /// <summary>Reads of a VM page (those of <c>GetDetailAsync</c>, same paths).</summary>
    public static IReadOnlyList<string> GuestPaths(string path, bool running, bool template)
    {
        // Order kept: config, state, then firewall options (the rules follow, only if the firewall is enabled).
        List<string> paths = [$"{path}/config", $"{path}/status/current"];
        if (!template)
            paths.Add($"{path}/firewall/options");
        if (running && !template)
            paths.Add($"{path}/pending");
        return paths;
    }

    public static string FirewallRulesPath(string path) => $"{path}/firewall/rules";

    /// <summary>Addresses read ahead: always for a container, for a QEMU VM only with "agent: 1" (otherwise Proxmox answers with an error).</summary>
    public static bool ReadsAgent(GuestType type, bool? agent) => type == GuestType.Lxc || agent == true;

    public static string AgentPath(string path, GuestType type) => type == GuestType.Lxc ? $"{path}/interfaces" : $"{path}/agent/network-get-interfaces";

    /// <summary>Node name without separator or dot (never another API path).</summary>
    public static bool SafeSegment(string node) => node.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && node.Length <= 64;
}

/// <summary>
///     Last known firewall state of each VM (page or read-ahead): enabled, its rules are read at the same time as its options
///     (one round trip less); otherwise afterwards, and only if it is (one call less for most VMs). Bounded.
/// </summary>
internal static class FirewallHints
{
    private const int MaxEntries = 20_000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _On = new(StringComparer.Ordinal);

    public static void Note(string datacenterId, string path, bool enabled)
    {
        var key = datacenterId + "|" + path;
        if (!enabled)
        {
            _On.TryRemove(key, out _);
            return;
        }

        if (_On.Count >= MaxEntries)
            _On.Clear();
        _On[key] = true;
    }

    /// <summary>Rules read in parallel with the options: only if the firewall was enabled at the last read.</summary>
    public static bool ReadRulesInParallel(string datacenterId, string path) => _On.ContainsKey(datacenterId + "|" + path);
}
