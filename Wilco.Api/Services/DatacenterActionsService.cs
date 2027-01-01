using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Datacenter actions for the scheduler, each one by the service that already does it: backup jobs (writes through the
///     arming veto), email report, vulnerability scan, service detection, connection test, token rights.
/// </summary>
public interface IDatacenterActionsService
{
    /// <summary>VMs (excluding templates) that no backup job covers, re-read right now.</summary>
    Task<IReadOnlyList<int>> UncoveredAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> guests, CancellationToken ct);

    /// <summary>One datacenter action; false if there was nothing to do (no job to clean up). Throws on failure.</summary>
    Task<bool> RunAsync(DatacenterRecord datacenter, ActionStepDto step, AppUser user, CancellationToken ct);
}

internal sealed class DatacenterActionsService(
    IInventoryService inventory,
    IClusterConfigService config,
    IReportMailService reports,
    IVulnerabilityScanService vulnerabilities,
    IServicesDetectionService services,
    IDatacenterService datacenters,
    ITokenRightsService rights,
    IAuditService audit,
    IProxmoxClientFactory clients) : IDatacenterActionsService
{
    public async Task<IReadOnlyList<int>> UncoveredAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var jobs = await JobsAsync(datacenter.Id, ct);
        return [.. BackupCoverageRules.Uncovered(guests.Where(g => !g.IsTemplate), jobs.Jobs, jobs.PbsNames, jobs.SkippedPrefixes).Select(g => g.VmId).Distinct().Order()];
    }

    public async Task<bool> RunAsync(DatacenterRecord datacenter, ActionStepDto step, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(step);
        var id = datacenter.Id;
        switch (step.Kind)
        {
            case ActionStepKind.BackupJobsCleanup:
                var existing = (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId).ToHashSet();
                var changed = false;
                var backupJobs = (await JobsAsync(id, ct)).Jobs;
                // A VM that the token no longer sees is missing from the inventory too: only a number that is free in the cluster leaves the jobs.
                foreach (var vmId in backupJobs.SelectMany(j => j.VmIds.Concat(j.Excluded)).Distinct().Where(v => !existing.Contains(v)).ToList())
                {
                    if (!await VmIds.IsFreeAsync(clients.CreateReader(datacenter), vmId, ct))
                        existing.Add(vmId);
                }

                foreach (var job in backupJobs)
                {
                    if (BackupCoverageRules.Cleaned(job, existing) is not { } kept)
                        continue;
                    await config.SaveBackupJobAsync(id, job.Id, ClusterConfigParsers.Request(job) with { VmIds = kept.VmIds, Excluded = kept.Excluded }, user, ct);
                    changed = true;
                }

                return changed;
            case ActionStepKind.BackupJobSwitch:
                var jobId = step.BackupJob ?? "";
                var jobs = await JobsAsync(id, ct);
                var current = jobs.Jobs.FirstOrDefault(j => j.Id == jobId)
                              ?? throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, Messages.DcActions_JobMissing, jobId));
                if (current.Enabled == step.JobEnabled)
                    return false;
                await config.ChangeBackupJobsAsync(id, new BackupJobsChangeRequest
                {
                    Change = step.JobEnabled ? BackupJobsChange.Enable : BackupJobsChange.Disable, JobIds = [jobId]
                }, user, ct);
                return true;
            case ActionStepKind.ReportSend:
                return await AuditedAsync(datacenter, user, AuditActions.ReportMailSend, async () => await reports.SendNowAsync(user, ct));
            case ActionStepKind.VulnerabilityScan:
                return await AuditedAsync(datacenter, user, AuditActions.VulnerabilityScan, async () =>
                {
                    var started = await vulnerabilities.StartAsync(user, ct, id);
                    return AuditDetail.Of(nameof(Messages.AuditText_VulnerabilityScan), started.Count, started.JobId);
                });
            case ActionStepKind.ServicesDetect:
                // Audited by the detection itself (9779).
                await services.StartAsync(user, ct);
                return true;
            case ActionStepKind.ConnectionTest:
                var endpoint = await datacenters.GetAsync(id, user, ct);
                var test = await datacenters.TestConnectionAsync(new ConnectionTestRequest
                {
                    DatacenterId = endpoint.Id,
                    Settings = new DatacenterUpsertRequest
                    {
                        Name = endpoint.Name, ApiUrl = endpoint.ApiUrl, FallbackUrls = endpoint.FallbackUrls, TokenId = endpoint.TokenId, VerifyTls = endpoint.VerifyTls,
                        TlsFingerprint = endpoint.TlsFingerprint, TlsCaCertificate = endpoint.TlsCaCertificate, Protection = endpoint.Protection
                    }
                }, user, ct);
                return test.Success ? true : throw new InvalidOperationException(test.ErrorMessage);
            case ActionStepKind.TokenRights:
                var verdict = await rights.CheckAsync(id, user, ct);
                return verdict.PermissionsRead
                    ? true
                    : throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, Messages.DcActions_Rights_Unread, verdict.PermissionsError));
            default:
                throw new InvalidOperationException(step.Kind.ToString());
        }
    }

    /// <summary>The datacenter's backup jobs; throws if reading them failed (nothing to do is not the same as unreadable).</summary>
    private async Task<BackupJobsDto> JobsAsync(string datacenterId, CancellationToken ct)
    {
        var jobs = await config.GetBackupJobsAsync(datacenterId, ct);
        return jobs.Error is { } error
            ? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.DcActions_JobsUnread, error))
            : jobs;
    }

    /// <summary>Action audited on success and on failure, under its code (the targeted datacenter in the detail).</summary>
    private async Task<bool> AuditedAsync(DatacenterRecord datacenter, AppUser user, string action, Func<Task<AuditDetail>> run)
    {
        try
        {
            var detail = await run();
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
                new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = detail });
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
                new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Details = ex.Message });
            throw;
        }
    }
}
