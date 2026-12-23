using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

public interface IGuestPendingReader
{
    /// <summary>
    ///     Pending updates of the VMs of a node, read with their software ("pkg-pending") when the configured interval has passed; a node
    ///     with a script too old is left alone (nothing read, no error).
    /// </summary>
    Task ReadPendingAsync(DatacenterRecord datacenter, string node, IReadOnlyList<GuestSummary> guests, CancellationToken ct);
}

/// <summary>
///     Pending VM updates ("pkg-pending"), read with their software by the services reading, at the
///     configured interval (Settings, 24 h by default): their number is written on "Update everything" and "Security only".
/// </summary>
internal sealed class GuestPendingReader(
    IGuestSoftwareStore software,
    IGuestPackageStore store,
    NodeSshService ssh,
    ISettingsService settings,
    TimeProvider time,
    ILogger<GuestPendingReader> logger) : IGuestPendingReader
{
    public async Task ReadPendingAsync(DatacenterRecord datacenter, string node, IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(guests);
        var now = time.GetUtcNow();
        var interval = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(PaquetsSettings.PendingHours)));
        var due = guests.Where(g => g is { IsRunning: true, IsTemplate: false }
                                    && (store.Pending(datacenter.Id, g.VmId) is not { } last || now - last.At >= interval)
                                    && software.Get(datacenter.Id, g.VmId) is { Read: { } read } && !PackageUpdateRules.Confined(read.Context, read.Enforcing)).ToList();
        if (due.Count == 0 || NodeSshRules.ListenArgument([.. due.Select(g => g.VmId)]) is not { } argument)
            return;
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        if (!joined.TryGetValue(node, out var version) || version is { } v && v < NodeSshRules.MinVersion(NodeSshCommand.PkgPending))
            return;
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.PkgPending, AppUser.System, static _ => Task.CompletedTask, ct, argument);
        if (!run.Success)
        {
            logger.LogDebug("Paquets en attente illisibles sur {Node} ({Datacenter}) : {Error}", node, datacenter.Name, run.Error);
            return;
        }

        foreach (var read in PackageUpdateRules.ParsePending(run.Output, [.. due.Select(g => g.VmId)]).Where(r => !r.Failed))
            store.RecordPending(datacenter.Id, read, now);
    }
}
