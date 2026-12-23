using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Simulate" the maintenance of the whole cluster: the launch preview (running operation, quorum, Ceph, migration plan),
///     then, for each server in order, the preview of its maintenance as its checks would redo it on its turn (blocked VMs,
///     locks, local disks, snapshots, updates). Nothing is written to Proxmox, no arming requested: it is only read.
/// </summary>
internal sealed partial class MaintenanceService
{
    public async Task<ClusterSimulationDto> SimulateClusterAsync(string datacenterId, ClusterUpdateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);
        if (request.LocalDisks.Values.Any(c => !MaintenanceLocalDiskRules.IsValid(c)))
            throw ApiException.Validation(Messages.Maintenance_LocalDisks_Invalid);
        if (ClusterZoneRefusal(request, null) is { } refused)
            throw ApiException.Validation(refused);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var preview = await ClusterPreviewAsync(datacenter, request.UpdateMode, request.Action, ct, request, reuseReads: true);
        var (ordered, invalid) = ClusterUpdatePlanner.Arrange(preview.Nodes, request.Order);
        if (invalid is not null)
            throw ApiException.Validation(invalid);
        // "Zone by zone": the servers in the order of the groups, as the job will follow them.
        if (preview.ByZone)
        {
            var byName = ordered.ToDictionary(n => n.Node, StringComparer.Ordinal);
            ordered = [.. ClusterServers(ordered, preview).Select(n => byName[n])];
        }

        var maintenance = ClusterMaintenanceRequest(request, preview);
        var lines = new List<ClusterSimulationLineDto> { ClusterSimulationRules.Datacenter(arming.IsArmed(user.ArmingId, datacenter), preview.Blocked, preview.Checks) };
        // Same refusal as "Run": a target storage for the local disks not chosen.
        if (preview.Plan is { } planned && MigrationStorageRules.MissingArrival(planned.ArrivalChoices, request.ArrivalStorages) is { } arrivalNode)
            lines.Add(ClusterSimulationRules.ArrivalMissing(arrivalNode));
        // Each group says what it will do: "together", or "node by node" with its reason.
        if (preview.ByZone)
            lines.AddRange(preview.Zones.Where(z => z.Nodes.Count > 1).Select(ClusterSimulationRules.Zone));
        // The server readings (read-only) are done together, bounded by the setting; the lines keep the chosen order.
        var surveys = new (MaintenancePreviewDto? Server, string? Error)[ordered.Count];
        var parallel = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.SimulationParallelism));
        await Parallel.ForEachAsync(Enumerable.Range(0, ordered.Count), new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (i, token) =>
        {
            var node = ordered[i];
            if (!node.Online || !ClusterMaintenanceActions.ToDo(request.Action, node))
                return;
            try
            {
                surveys[i] = (Preview(datacenter, await SurveyAsync(datacenter, node.Node, maintenance, token, reuseReads: true)), null);
            }
            catch (ApiException ex)
            {
                surveys[i] = (null, ex.Message);
            }
        });
        for (var i = 0; i < ordered.Count; i++)
            lines.Add(ClusterSimulationRules.Server(request.Action, ordered[i], surveys[i].Server, preview.Plan?.Steps.FirstOrDefault(s => s.Node == ordered[i].Node), surveys[i].Error));

        logger.LogInformation("Simulation de la maintenance du cluster {Datacenter} ({Action}) par {User}", datacenter.Name, request.Action, user.Email);
        return ClusterSimulationRules.Assemble(lines);
    }

    /// <summary>
    ///     "Confirm" the maintenance of a single node: the refusals of "Run" (another maintenance on the cluster or the node), then
    ///     the preview read again as at launch (quorum, Ceph, HA, running backups, maintenance key, evacuation plan, VMs that
    ///     cannot leave). No reservation, no write to Proxmox, no arming requested: it is only read.
    /// </summary>
    public async Task<ClusterSimulationDto> SimulateAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        Validate(node, request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        string? refusal = null;
        if (maintenances.ActiveCluster(datacenter.Id) is { } cluster)
            refusal = F(Messages.ClusterUpdate_Running, datacenter.Name, cluster.Title);
        else if (maintenances.Active(datacenter.Id, node) is { } running)
            refusal = F(Messages.Maintenance_AlreadyRunning, node, running.Title);
        else if (MaintenancePlanner.ConcurrencyCheck(node, maintenances.TitlesIn(datacenter.Id)) is (MaintenanceCheckStatus.Blocking, var other))
            refusal = other;

        // Read again as at launch (not the preview readings): the verdict is the one "Run" would give. Member node: the
        // same limit as at launch, then nothing named of what it does not see.
        var limit = await LimitAsync(datacenter, null, ct);
        var preview = Preview(datacenter, await SurveyAsync(datacenter, node, NodeMaintenanceRules.Restrict(request, limit, node), ct, limit: limit));
        logger.LogInformation("Simulation de la maintenance de {Node} sur {Datacenter} par {User}", node, datacenter.Name, user.Email);
        var simulation = ClusterSimulationRules.Node(node, arming.IsArmed(user.ArmingId, datacenter), refusal, preview,
            request.NonMigratable == MaintenanceNonMigratable.Shutdown, MaintenancePlanner.NodeGoesDown(preview.Operations, preview.UpdateInPlace),
            // Same refusal as "Run" (like the cluster): target storage for local disks not chosen, or not existing on the target node.
            MigrationStorageRules.MissingArrival(preview.ArrivalChoices, request.ArrivalStorages) is { } arrivalNode
                ? ClusterSimulationRules.ArrivalMissing(arrivalNode, request.ArrivalStorages.GetValueOrDefault(arrivalNode)) : null);
        return limit is null ? simulation : MaintenanceProjection.Simulation(simulation, limit.Mask);
    }
}
