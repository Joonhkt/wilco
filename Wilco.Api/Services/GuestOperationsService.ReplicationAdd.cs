using Entities.Models;
using Wilco.Api.Auth;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     Creates the ZFS replication of a VM to another node (<c>POST /cluster/replication</c>, local type), armed and audited. The job
    ///     "vm-n" and the schedule are decided by the caller (<c>ReplicationPlanRules</c>).
    /// </summary>
    Task<OperationResult> CreateReplicationAsync(string datacenterId, int vmId, string jobId, string target, string schedule, AppUser user, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> CreateReplicationAsync(string datacenterId, int vmId, string jobId, string target, string schedule, AppUser user, CancellationToken ct)
    {
        if (!ReplicationJobId().IsMatch(jobId))
            throw Exceptions.ApiException.Validation($"replication job '{jobId}'");
        if (Entities.Validation.ProxmoxValidator.NodeName(target) is { } error)
            throw Exceptions.ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (string.Equals(context.Guest.Node, target, StringComparison.Ordinal))
            throw Exceptions.ApiException.InvalidState(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Sante_Gestes2_Repl_SameNode, target));
        var form = new Dictionary<string, string?> { ["id"] = jobId, ["target"] = target, ["type"] = "local", ["schedule"] = schedule, ["comment"] = "Wilco" };
        return await ExecuteAsync(context, user, AuditActions.ReplicationAdd, "", $"job={jobId}; target={target}; schedule={schedule}",
            client => client.PostAsync("cluster/replication", form, ct), changesInventory: false, ct: ct);
    }
}
