using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Restart Ceph on a node" (Tools › Ceph, no. 32·13): the Ceph daemons of a node restarted one by one, without rebooting the
///     node; before each one Ceph says whether it can stop (<see cref="ICephStopReader" />, "ceph … ok-to-stop"), the active MDS first hands over
///     to a standby, each one is awaited back with healthy PGs. An unread answer counts as "no": nothing is restarted blindly. "Align"
///     restarts its services through the same step (<see cref="SafeRestartStep" />). Rules: <see cref="CephAlignRules" />.
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<CephRestartPlanDto> RestartPlanAsync(string datacenterId, string node, CancellationToken ct)
    {
        node = ValidNode(node);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        var mds = await MdsListAsync(datacenter, node, ct);
        var refusals = CephAlignRules.RestartRefusals(overview, node, mds).ToList();
        var keyMissing = (await OsdBySshAsync(datacenter, ct))(node) ? null : F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(node));
        if (keyMissing is not null)
            refusals.Add(keyMissing);
        if (Running(datacenter.Id) is { } running)
            refusals.Add(F(Messages.Ceph_Busy, running.Title));
        if (CephAlignRules.RestartPlan(overview, node, mds) is not { } plan)
            return new CephRestartPlanDto { Node = node, Refusals = refusals, KeyMissing = keyMissing };

        var reading = await ReadStopAsync(datacenter, node, ct);
        var active = plan.Mds.Any(s => CephAlignRules.IsActiveMds(mds, s.MdsName!));
        var standby = plan.Mds.Any(s => CephAlignRules.HasStandbyMds(mds, s.MdsName!));
        var monitor = plan.HasMonitor ? Stop(reading?.Monitors) : null;
        var osds = plan.Osds.Count > 0 ? Stop(reading?.Osds) : null;
        var mdsStop = plan.Mds.Count > 0 ? Stop(active ? reading?.Mds : new CephStopVerdict(CephStopAnswer.Yes, null)) : null;
        // An active MDS without a standby is left as is by the job (warned): it does not block the other daemons.
        var mdsBlocks = mdsStop is { Answer: CephStopAnswer.Unknown } || (mdsStop is { Answer: CephStopAnswer.No } && standby);
        return new CephRestartPlanDto
        {
            Node = node, Services = [.. plan.Services.Select(s => s.Name)], Refusals = refusals, Monitor = monitor, Osds = osds, Mds = mdsStop,
            MdsActive = active, MdsStandby = standby, KeyMissing = keyMissing,
            CanRestart = refusals.Count == 0 && (monitor?.Answer is null or CephStopAnswer.Yes) && (osds?.Answer is null or CephStopAnswer.Yes) && !mdsBlocks
        };
    }

    public async Task<JobDto> RestartNodeAsync(string datacenterId, CephRestartRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var node = ValidNode(request.Node);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Before any action: no Ceph operation nor maintenance in progress, healthy Ceph, monitors in quorum, key installed, Ceph read. Refusals audited.
        if (Running(datacenter.Id) is { } running)
            throw await RefuseRestartAsync(datacenter, user, node, ApiException.Conflict(F(Messages.Ceph_Busy, running.Title), JobRules.PagePath(running.Id)));
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        var mds = await MdsListAsync(datacenter, node, ct);
        if (CephAlignRules.RestartRefusals(overview, node, mds) is { Count: > 0 } reasons)
            throw await RefuseRestartAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephRestart_Refused, string.Join(Words.Semicolon, reasons))));
        var plan = CephAlignRules.RestartPlan(overview, node, mds)!;
        if (!(await OsdBySshAsync(datacenter, ct))(node))
            throw await RefuseRestartAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(node))));
        var reading = await ReadStopAsync(datacenter, node, ct);
        var activeMds = plan.Mds.Any(s => CephAlignRules.IsActiveMds(mds, s.MdsName!));
        if (Unread(reading, plan, activeMds) is { } unread)
            throw await RefuseRestartAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephRestart_Unknown, unread)));

        var run = new AlignRun();
        var inBefore = overview.Hosts.SelectMany(h => h.Osds).ToDictionary(o => o.Id, o => o.In);
        var steps = new List<JobStep> { AlignNooutStep(datacenter, user, node, run, AuditActions.CephDaemonsRestart) with { Guard = true } };
        steps.AddRange(plan.Services.Select(service =>
            SafeRestartStep(datacenter, user, service, service.OsdId is { } id && inBefore.GetValueOrDefault(id, true), AuditActions.CephDaemonsRestart) with { Guard = true }));
        steps.Add(AlignNooutEndStep(datacenter, user, node, run, AuditActions.CephDaemonsRestart) with { Closing = true, Always = true });
        steps.Add(new JobStep(Messages.CephRestart_Step_Check, async (context, token) =>
        {
            var after = await ceph.GetOverviewAsync(datacenter.Id, true, token);
            if (!CephAlignRules.IsSettled(after))
                throw ApiException.InvalidState(after.Available ? string.Join(Words.Semicolon, CephSiteRules.HealthReasons(after)) : Messages.CephOsd_Health_Unreadable);
            await context.ReportAsync(F(Messages.CephRestart_Settled, node));
            return null;
        }) { Closing = true });

        var title = F(Messages.CephRestart_Title, node);
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(ToolIds.CephRestart, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    private static string ValidNode(string? node)
    {
        var name = node?.Trim() ?? "";
        return ProxmoxValidator.NodeName(name) is { } invalid ? throw ApiException.Validation(invalid) : name;
    }

    /// <summary>Restart refused before launch: audited (the requested node and the reason), then the error.</summary>
    private async Task<ApiException> RefuseRestartAsync(DatacenterRecord datacenter, AppUser user, string node, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.CephDaemonsRestart, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.CephRestart_Title), node), refusal.Message) });
        return refusal;
    }

    /// <summary>Daemons of the node asked about together from Ceph (preview and check before launch); null without a reader (Ceph not read).</summary>
    private async Task<CephStopReading?> ReadStopAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        cephStop is null ? null : await cephStop.ReadAsync(datacenter, [node], ct);

    /// <summary>Family that the node carries and that Ceph could not report on (its reason), otherwise null. An MDS that is only standby is not
    /// asked about.</summary>
    private static string? Unread(CephStopReading? reading, CephAlignPlan plan, bool activeMds)
    {
        if (reading is null)
            return Messages.NodeSsh_NoKey;
        var asked = new List<CephStopVerdict>();
        if (plan.HasMonitor)
            asked.Add(reading.Monitors);
        if (plan.Osds.Count > 0)
            asked.Add(reading.Osds);
        if (activeMds)
            asked.Add(reading.Mds);
        return asked.FirstOrDefault(v => v.Answer == CephStopAnswer.Unknown) is { } unknown ? unknown.Detail ?? "" : null;
    }

    private static CephRestartStopDto Stop(CephStopVerdict? verdict) => verdict switch
    {
        null => new CephRestartStopDto { Answer = CephStopAnswer.Unknown, Text = F(Messages.CephRestart_Unknown, Messages.NodeSsh_NoKey) },
        { Answer: CephStopAnswer.Yes } => new CephRestartStopDto { Answer = CephStopAnswer.Yes },
        { Answer: CephStopAnswer.No } => new CephRestartStopDto { Answer = CephStopAnswer.No, Text = verdict.Detail },
        _ => new CephRestartStopDto { Answer = CephStopAnswer.Unknown, Text = F(Messages.CephRestart_Unknown, verdict.Detail ?? "") }
    };

    /// <summary>MDS of the cluster (GET /nodes/{node}/ceph/mds); unreadable or without CephFS: none (no MDS is then restarted).</summary>
    private async Task<IReadOnlyList<CephMdsDto>> MdsListAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            return CephCreateParsers.Mds(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct));
        }
        catch (ApiException)
        {
            return [];
        }
    }

    /// <summary>
    ///     One step per daemon, shared by "Restart Ceph" and "Align": Ceph agrees to stop it (otherwise asked again until the
    ///     "ceph.osd.retour" delay, then failure; not read: failure), active MDS handed over to a standby first (without a standby: left as is, warned),
    ///     restart (srvrestart task tracked), then wait for it to be back with healthy PGs. A failed step stops what follows.
    /// </summary>
    private JobStep SafeRestartStep(DatacenterRecord datacenter, AppUser user, CephAlignService service, bool osdWasIn, string auditAction)
    {
        var label = F(Messages.CephOsd_Step_Restart, service.Name);
        return new JobStep(label, async (context, token) =>
        {
            if (service.Kind == CephAlignKind.Mds)
            {
                var name = service.MdsName ?? service.Node;
                var mds = await MdsListAsync(datacenter, service.Node, token);
                var active = CephAlignRules.IsActiveMds(mds, name);
                if (active && !CephAlignRules.HasStandbyMds(mds, name))
                {
                    context.Warn(F(Messages.CephRestart_MdsAlone, name));
                    return null;
                }

                await WaitCephAgreesAsync(datacenter, service, context, token);
                if (active)
                {
                    var argument = NodeSshRules.CephDaemonArgument(name) ?? throw ApiException.Validation(F(Messages.CephRestart_Unknown, name));
                    await SiteShellAsync(datacenter, user, service.Node, NodeSshCommand.CephMdsFail, argument, context, token);
                    await context.ReportAsync(F(Messages.CephRestart_MdsHandedOver, name));
                }
            }
            else
                await WaitCephAgreesAsync(datacenter, service, context, token);

            return await WriteAsync(datacenter, user, auditAction, service.Node, label,
                w => w.PostAsync($"nodes/{service.Node}/ceph/restart", [new("service", service.Name)], token));
        }, token => WaitServiceBackAsync(datacenter, service, osdWasIn, token));
    }

    /// <summary>
    ///     Ceph says that this daemon can stop now ("ceph-ok-to-stop", a single daemon); "no": asked again at the polling interval
    ///     until the "ceph.osd.retour" delay, then failure with Ceph's sentence; not read: failure at once. The manager is not asked about.
    ///     Job interrupted during the wait: the step stops there, the daemon is not restarted (nothing had been written yet).
    /// </summary>
    private async Task WaitCephAgreesAsync(DatacenterRecord datacenter, CephAlignService service, JobStepContext context, CancellationToken token)
    {
        if (service.StopId is not { } id)
            return;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, context.Interrupted);
        var ct = wait.Token;
        if (cephStop is null)
            throw ApiException.InvalidState(F(Messages.CephRestart_Unknown, Messages.NodeSsh_NoKey));
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        var tries = 0;
        while (true)
        {
            var verdict = await cephStop.ReadServiceAsync(datacenter, service.Node, StopKind(service.Kind), id, ct);
            ct.ThrowIfCancellationRequested();
            if (verdict.Answer == CephStopAnswer.Yes)
            {
                // The displayed wait is replaced: otherwise it would stay as the summary of the step.
                if (tries > 0)
                    await context.ReportAsync(F(Messages.CephRestart_Agreed, service.Name));
                return;
            }

            if (verdict.Answer == CephStopAnswer.Unknown)
                throw ApiException.InvalidState(F(Messages.CephRestart_Unknown, verdict.Detail ?? ""));
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephRestart_Busy, service.Name, verdict.Detail ?? ""));
            // Ceph says "not yet": the step says so live (attempt and time limit) instead of staying "In progress" without a word.
            await context.ReportAsync(F(Messages.CephRestart_Waiting, service.Name, ++tries, deadline.ToLocalTime()));
            await Task.Delay(poll, time, ct);
        }
    }

    private static string StopKind(CephAlignKind kind) => kind switch
    {
        CephAlignKind.Monitor => "mon",
        CephAlignKind.Mds => "mds",
        _ => "osd"
    };
}
