using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>Datacenter replications (Replication tab): cluster configuration and state read on the online nodes.</summary>
    Task<ReplicationJobsDto> GetReplicationJobsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Log of the last run of a job, read on the node of its VM (read only, without arming).</summary>
    Task<ReplicationLogDto> GetReplicationLogAsync(string datacenterId, string jobId, CancellationToken ct);

    /// <summary>Schedule, rate and comment of a job (code 1187), armed and audited; the target does not change.</summary>
    Task<OperationResult> UpdateReplicationAsync(string datacenterId, string jobId, ReplicationJobRequest request, AppUser user, CancellationToken ct);

    /// <summary>Disables or re-enables a job (code 1188), armed and audited.</summary>
    Task<OperationResult> SetReplicationEnabledAsync(string datacenterId, string jobId, bool enabled, AppUser user, CancellationToken ct);

    /// <summary>Deletes a job, its number retyped (code 1189): the copy on the target is erased at the next run; the VM does not move.</summary>
    Task<OperationResult> DeleteReplicationAsync(string datacenterId, string jobId, string? confirm, AppUser user, CancellationToken ct);
}

/// <summary>pvesr replications seen and set from the Replication tab of the datacenter: every write by ExecuteAsync (VM of the job).</summary>
internal sealed partial class GuestOperationsService
{
    /// <summary>Maximum log lines read.</summary>
    private const int ReplicationLogLimit = 500;

    public async Task<ReplicationJobsDto> GetReplicationJobsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var config = await reader.GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        if (config.Count == 0)
            return new ReplicationJobsDto();
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var snapshot = await ClusterFacts.ReadReplicationAsync(reader, nodes, ct);
        var states = snapshot.Jobs.ToDictionary(j => j.Id, StringComparer.Ordinal);
        var now = time.GetUtcNow();
        var lateHours = (int)settings.GetInteger(HealthSettings.ReplicationLateHours);
        return new ReplicationJobsDto
        {
            Error = snapshot.Error?.ToString(),
            Jobs =
            [
                .. config.Where(j => j.Id.Length > 0).OrderBy(j => j.Guest ?? ReplicationJobRules.VmId(j.Id) ?? 0).ThenBy(j => j.Id, StringComparer.Ordinal).Select(j =>
                {
                    var state = states.GetValueOrDefault(j.Id);
                    var lastSync = Seconds(state?.LastSync);
                    var disabled = j.Disabled == 1;
                    return new ReplicationJobDto
                    {
                        Id = j.Id, VmId = j.Guest ?? ReplicationJobRules.VmId(j.Id) ?? 0, Source = state?.Source ?? j.Source, Target = j.Target, Schedule = j.Schedule ?? "*/15",
                        Rate = j.Rate, Comment = j.Comment, Disabled = disabled, LastSync = lastSync, NextSync = Seconds(state?.NextSync),
                        Duration = state?.Duration, FailCount = state?.FailCount ?? 0, Error = state?.Error, Removing = !string.IsNullOrEmpty(j.RemoveJob),
                        Status = ReplicationJobRules.Status(disabled, lastSync, state?.FailCount ?? 0, state?.Error, now, lateHours)
                    };
                })
            ]
        };

        static DateTimeOffset? Seconds(long? unix) => unix is > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix.Value) : null;
    }

    public async Task<ReplicationLogDto> GetReplicationLogAsync(string datacenterId, string jobId, CancellationToken ct)
    {
        var vmId = ReplicationVm(jobId);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var lines = await clients.CreateReader(context.Datacenter).GetAsync<List<PveLogLine>>(
            $"nodes/{context.Guest.Node}/replication/{Uri.EscapeDataString(jobId)}/log?limit={ReplicationLogLimit.ToString(CultureInfo.InvariantCulture)}", ct: ct);
        return new ReplicationLogDto { Lines = [.. lines.OrderBy(l => l.N).Select(l => l.T ?? "")] };
    }

    public async Task<OperationResult> UpdateReplicationAsync(string datacenterId, string jobId, ReplicationJobRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProxmoxValidator.ReplicationJob(request) is { } invalid)
            throw ApiException.Validation(invalid);
        var (context, previous) = await ReplicationJobAsync(datacenterId, jobId, ct);
        var form = ReplicationJobRules.Form(request, new ReplicationJobDto { Id = jobId, Schedule = previous.Schedule, Rate = previous.Rate, Comment = previous.Comment });
        var before = $"schedule={previous.Schedule ?? "*/15"}; rate={previous.Rate?.ToString(CultureInfo.InvariantCulture) ?? "-"}; comment={previous.Comment ?? "-"}";
        return await ExecuteAsync(context, user, AuditActions.ReplicationUpdate, "",
            $"job={jobId}; {before} → {string.Join(' ', form.Select(p => $"{p.Key}={p.Value}"))}",
            client => client.PutAsync($"cluster/replication/{Uri.EscapeDataString(jobId)}", form, ct), changesInventory: false, ct: ct);
    }

    public async Task<OperationResult> SetReplicationEnabledAsync(string datacenterId, string jobId, bool enabled, AppUser user, CancellationToken ct)
    {
        var (context, _) = await ReplicationJobAsync(datacenterId, jobId, ct);
        var form = enabled ? new Dictionary<string, string?> { ["delete"] = "disable" } : new Dictionary<string, string?> { ["disable"] = "1" };
        return await ExecuteAsync(context, user, AuditActions.ReplicationToggle, "", $"job={jobId}; {(enabled ? "remise" : "coupée")}",
            client => client.PutAsync($"cluster/replication/{Uri.EscapeDataString(jobId)}", form, ct), changesInventory: false, ct: ct);
    }

    public async Task<OperationResult> DeleteReplicationAsync(string datacenterId, string jobId, string? confirm, AppUser user, CancellationToken ct)
    {
        var (context, previous) = await ReplicationJobAsync(datacenterId, jobId, ct);
        if (!ConfirmNameRules.Matches(confirm, jobId))
            throw ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClusterConfig_ConfirmName, jobId));
        return await ExecuteAsync(context, user, AuditActions.ReplicationDelete, "", $"job={jobId}; target={previous.Target}; schedule={previous.Schedule}",
            client => client.DeleteAsync($"cluster/replication/{Uri.EscapeDataString(jobId)}", ct: ct), changesInventory: false, ct: ct);
    }

    /// <summary>VM of the job read again in the inventory (its node changes after a migration) and job configuration read again from Proxmox.</summary>
    private async Task<(GuestContext Context, PveReplicationJob Job)> ReplicationJobAsync(string datacenterId, string jobId, CancellationToken ct)
    {
        var vmId = ReplicationVm(jobId);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var jobs = await clients.CreateReader(context.Datacenter).GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        var job = jobs.FirstOrDefault(j => j.Id == jobId)
                  ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Replication_NotFound, jobId));
        return (context, job);
    }

    private static int ReplicationVm(string jobId) =>
        ReplicationJobId().IsMatch(jobId ?? "") && ReplicationJobRules.VmId(jobId) is { } vmId
            ? vmId
            : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Replication_BadId, jobId));

    /// <summary>Line of a Proxmox log (GET …/log): number and text.</summary>
    private sealed record PveLogLine(int N, string? T);
}
