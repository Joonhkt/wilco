using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Machines of a maintenance: taken at its launch, kept with its job, compared before each stop, move and start.</summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Identity of the machines the maintenance may stop, move or start: those of <paramref name="node" /> and the ones still to bring back to it;
    ///     null: the whole datacenter. A machine whose configuration cannot be read is left out: it is confirmed when its node is planned.
    /// </summary>
    private async Task<IReadOnlyList<GuestIdentity>> LaunchedGuestsAsync(DatacenterRecord datacenter, string? node, CancellationToken ct)
    {
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var away = node is null ? [] : (await evacuations.PendingAsync(datacenter.Id, node, ct)).Select(p => p.VmId).ToHashSet();
        var targets = all.Where(g => node is null || g.Node == node || away.Contains(g.VmId))
            .Select(g => new GuestTarget { DatacenterId = datacenter.Id, VmId = g.VmId, Name = g.Name }).ToList();
        if (targets.Count == 0)
            return [];
        var gate = await guests.ConfirmShownAsync(targets, ct, harmless: true);
        return [.. targets.Select(gate.Confirmed).OfType<GuestIdentity>()];
    }

    private KeptGuests? Keep(IReadOnlyList<GuestIdentity> launched) =>
        launched.Count == 0 ? null : new KeptGuests(guests.KeptGate(launched), launched.Select(g => g.VmId).ToHashSet());

    /// <summary>Gate of this machine: the one of the launch, otherwise (machine unknown then) the one taken when its node was planned.</summary>
    private static IGuestGate? GateOf(MaintenanceRun run, int vmId) =>
        run.Kept is { } kept && kept.VmIds.Contains(vmId) ? kept.Gate : run.StopGates.GetValueOrDefault(vmId);

    /// <summary>
    ///     Just before a migration order: false if the number is now another machine's, which is neither moved nor stopped; the "empty node"
    ///     question then names it before any update or restart.
    /// </summary>
    private static async Task<bool> StillOursAsync(MaintenanceRun run, int vmId, bool evacuate, JobStepContext context, CancellationToken ct)
    {
        if (GateOf(run, vmId) is not { } gate)
            return true;
        var name = gate.Confirmed(Shown(run, vmId, "?"))?.Name ?? $"{vmId}";
        string message;
        try
        {
            await gate.PassAsync(Shown(run, vmId, name), ct);
            return true;
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            // Gone: the migration itself says so.
            return true;
        }
        catch (ApiException ex) when (ex is GuestIdentityUnprovenException || ex.Code == ApiErrorCodes.InvalidState)
        {
            message = F(Messages.Maintenance_Move_NotOurs, name, vmId, ex.Message);
        }

        if (evacuate)
            run.LeftRunning[vmId] = name;
        await context.ReportAsync(message);
        context.Warn(message);
        return false;
    }

    /// <summary>Gate on the machines of the launch, and their numbers.</summary>
    private sealed record KeptGuests(IGuestGate Gate, IReadOnlySet<int> VmIds);
}
