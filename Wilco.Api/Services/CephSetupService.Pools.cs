using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Ceph actions on PGs and pools through the SSH key: deep scrub (no. 32·55), repair of a damaged PG (32·56),
///     size quota of a pool (32·54). Each reads Ceph again, refuses what Ceph contradicts, then goes through <see cref="NodeSshService" /> (arming,
///     audit of success and failure). Rules: <see cref="CephPoolRules" />.
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<OperationResult> ScrubAsync(string datacenterId, CephScrubRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var argument = CephPoolRules.ScrubArgument(request.Pg, request.Pool) ?? throw ApiException.Validation(Messages.Ceph_Pool_Invalid);
        var (datacenter, overview, node) = await GestureNodeAsync(datacenterId, ct);
        if (request.Pool is { } pool && overview.Pools.All(p => p.Name != pool))
            throw ApiException.NotFound(F(Messages.Ceph_Pg_UnknownPool, pool));
        if (CephPoolRules.ScrubBlockedBy(overview.Flags.Select(f => f.Name)) is { } flag)
            throw ApiException.InvalidState(F(Messages.Ceph_Scrub_Blocked, flag));
        // Not armed: refused right away (checked again by the SSH key at the time of the step).
        await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.CephDeepScrub, ct);
        // Tracked as a one-step job: the verification is seen in Tasks like the other Ceph actions.
        var target = request.Pg ?? request.Pool ?? "";
        var title = F(Messages.Ceph_Scrub_Job, target);
        var step = new JobStep(title, async (context, token) =>
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephDeepScrub, user, _ => Task.CompletedTask, token, argument,
                auditDetails: F(Messages.Ceph_Scrub_Audit, target));
            Done(run);
            await context.ReportAsync(F(Messages.Ceph_Scrub_Started, target, node));
            return null;
        });
        var job = await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephScrub, title, datacenter, user, [step], 1, OriginPath(datacenter)), ct);
        return new OperationResult { Job = job };
    }

    public async Task<OperationResult> RepairPgAsync(string datacenterId, CephPgRepairRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CephPoolRules.IsPgId(request.Pg))
            throw ApiException.Validation(Messages.Ceph_Pg_Invalid);
        var (datacenter, overview, node) = await GestureNodeAsync(datacenterId, ct);
        // Only a PG that Ceph currently reports as damaged is repaired.
        if (!CephPoolRules.DamagedPgs(overview.Checks).Contains(request.Pg, StringComparer.Ordinal))
            throw ApiException.InvalidState(F(Messages.Ceph_Repair_NotDamaged, request.Pg));
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephPgRepair, user, _ => Task.CompletedTask, ct, request.Pg, auditDetails: F(Messages.Ceph_Repair_Audit, request.Pg));
        return Done(run);
    }

    public async Task<OperationResult> SetQuotaAsync(string datacenterId, string pool, CephQuotaRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var argument = CephPoolRules.QuotaArgument(pool, request.Bytes) ?? throw ApiException.Validation(Messages.Ceph_Pool_Invalid);
        var (datacenter, overview, node) = await GestureNodeAsync(datacenterId, ct);
        var current = overview.Pools.FirstOrDefault(p => p.Name == pool) ?? throw ApiException.NotFound(F(Messages.Ceph_Pg_UnknownPool, pool));
        var none = Messages.Ceph_Pool_NoQuota;
        var details = F(Messages.Ceph_Pool_QuotaAudit, pool, current.QuotaBytes is > 0 ? DisplayFormat.Bytes(current.QuotaBytes.Value) : none,
            request.Bytes > 0 ? DisplayFormat.Bytes(request.Bytes) : none);
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephPoolQuota, user, _ => Task.CompletedTask, ct, argument, auditDetails: details);
        quotaReader?.Forget(datacenter.Id);
        return Done(run);
    }

    /// <summary>Datacenter, Ceph read again and node whose SSH key is up to date; otherwise refusal stated plainly (Ceph operation running, Ceph
    /// unreadable).</summary>
    private async Task<(Wilco.Api.Data.DatacenterRecord Datacenter, CephOverviewDto Overview, string Node)> GestureNodeAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        EnsureIdle(datacenter.Id);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephOsd_Health_Unreadable);
        var node = await CleanNodeAsync(datacenter, overview, NodeSshRules.CephPoolSince, ct)
                   ?? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Gesture_NoNode, NodeSshRules.CephPoolSince));
        return (datacenter, overview, node);
    }

    private static OperationResult Done(NodeSshRun run) =>
        run.Success ? new OperationResult() : throw ApiException.InvalidState(run.Error ?? run.Tail ?? Messages.Ceph_Pool_Invalid);
}
