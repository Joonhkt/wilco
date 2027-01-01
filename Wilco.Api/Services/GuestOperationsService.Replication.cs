using Wilco.Api.Auth;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>pvesr replication of a VM, as seen by Health: failing (last error) or late (last sync too old); <paramref name="Removing" />: marked for removal.</summary>
public sealed record ReplicationJobState(string Id, int VmId, string? Target, bool Failed, string? Error, int FailCount, bool Removing = false);

public partial interface IGuestOperationsService
{
    /// <summary>Replications failing or without a successful sync for <paramref name="lateHours" /> hours (same rules as Health).</summary>
    Task<IReadOnlyList<ReplicationJobState>> GetReplicationIssuesAsync(string datacenterId, int lateHours, CancellationToken ct);

    /// <summary>Reruns a replication right away (<c>POST /nodes/{n}/replication/{id}/schedule_now</c>), armed and audited.</summary>
    Task<OperationResult> ReplicateNowAsync(string datacenterId, int vmId, string jobId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Repairs an HA service in error without stopping the VM: resource removed, forgotten by the manager, then put back with the same options
    ///     (<see cref="Entities.Services.HaRepairRules" />), armed and audited (code 1124). Failure to put back: error with the recovery command.
    /// </summary>
    Task<OperationResult> RepairHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Takes the VM out of HA for the duration of a migration (resource removed, VM untouched);
    ///     returns the options read for putting it back.</summary>
    Task<HaResourceOptions> TakeOutOfHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Puts the VM back under HA with the options read before removal, once the service is forgotten by the manager (token ignored: the put-back
    ///     always runs). Returns null if the service is no longer in error, otherwise the message to say; failure: error with the recovery command.
    /// </summary>
    Task<string?> PutBackUnderHaAsync(string datacenterId, int vmId, HaResourceOptions options, AppUser user, CancellationToken ct);

    /// <summary>Pending put-back (VM taken out of HA by wilco, not put back) done with the options kept in the database: Health item, resumed at startup.</summary>
    Task<OperationResult> PutBackPendingAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Options kept of a pending put-back; null: none.</summary>
    Task<HaResourceOptions?> PendingPutBackAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Put-back held by this process (maintenance migration in progress): Health does not offer it; null: already held.</summary>
    IDisposable? HoldPutBack(string datacenterId, int vmId);
}

internal sealed partial class GuestOperationsService
{
    public async Task<IReadOnlyList<ReplicationJobState>> GetReplicationIssuesAsync(string datacenterId, int lateHours, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var snapshot = await ClusterFacts.ReadReplicationAsync(clients.CreateReader(datacenter), nodes, ct);
        var (failed, late) = NodeHealthRules.Replication(snapshot.Jobs, time.GetUtcNow(), lateHours);
        return
        [
            .. failed.Concat(late).Where(j => j.Guest is not null)
                .Select(j => new ReplicationJobState(j.Id, j.Guest!.Value, j.Target, failed.Contains(j), j.Error, j.FailCount ?? 0, !string.IsNullOrEmpty(j.RemoveJob)))
        ];
    }

    public async Task<OperationResult> ReplicateNowAsync(string datacenterId, int vmId, string jobId, AppUser user, CancellationToken ct)
    {
        if (!ReplicationJobId().IsMatch(jobId))
            throw Exceptions.ApiException.Validation(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Replication_BadId, jobId));
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        // Marked for removal: running it erases the copy of the disks on the target, it is no longer a sync.
        var configured = await clients.CreateReader(context.Datacenter).GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        if (configured.Any(j => j.Id == jobId && !string.IsNullOrEmpty(j.RemoveJob)))
            throw await RefusedAsync(context, user, AuditActions.ReplicationRun,
                Exceptions.ApiException.InvalidState(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Replication_Removing, jobId)));
        // Replication starts from the node that carries the VM (its source); the node changes after a migration, hence FindGuestAsync.
        return await ExecuteAsync(context, user, AuditActions.ReplicationRun, "", $"job={jobId}; schedule_now",
            client => client.PostAsync($"nodes/{context.Guest.Node}/replication/{Uri.EscapeDataString(jobId)}/schedule_now", null, ct), changesInventory: false, ct: ct);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d+-\d+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ReplicationJobId();
}
