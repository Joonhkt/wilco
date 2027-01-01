using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Align" (no. 32·81): a node whose Ceph is behind is brought to the version of the others. Rules: <see cref="CephAlignRules" />.
///     Every write goes through the armed client or the maintenance SSH key (arming, "CephAlign" audit on success as on failure).
/// </summary>
internal sealed partial class CephSetupService
{
    /// <summary>noout set by the job (and so to be removed at its end); already set: left as is; unreadable: set, and never removed.</summary>
    private sealed class AlignRun
    {
        public bool NooutOwned { get; set; }
        public bool NooutUnknown { get; set; }
    }

    public async Task<IReadOnlyList<string>> BehindNodesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return CephAlignRules.Behind(await ceph.GetOverviewAsync(datacenter.Id, true, ct));
    }

    public async Task<JobDto> AlignAsync(string datacenterId, CephAlignRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var node = request.Node?.Trim() ?? "";
        // Typed by the client: checked before it goes into the path of a Proxmox read.
        if (ProxmoxValidator.NodeName(node) is { } nodeError)
            throw ApiException.Validation(nodeError);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        var mds = await MdsListAsync(datacenter, node, ct);
        // Before any action: a node behind, healthy Ceph, monitors in quorum, SSH key installed (the Ceph packages require root). Refusals audited.
        if (CephAlignRules.Plan(overview, node, mds) is not { } plan)
            throw await RefuseAlignAsync(datacenter, user, node, overview.Available
                ? ApiException.Validation(F(Messages.CephAlign_NotBehind, node))
                : ApiException.InvalidState(Messages.CephOsd_Health_Unreadable));
        if (CephAlignRules.Refusals(overview, node) is { Count: > 0 } reasons)
            throw await RefuseAlignAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephAlign_Refused, string.Join(Words.Semicolon, reasons))));
        if (!(await OsdBySshAsync(datacenter, ct))(node))
            throw await RefuseAlignAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(node))));
        // Every restart asks for Ceph's approval: if unreadable, refused before the packages rather than failing after them.
        if (Unread(await ReadStopAsync(datacenter, node, ct), plan, plan.Mds.Any(s => CephAlignRules.IsActiveMds(mds, s.MdsName!))) is { } unread)
            throw await RefuseAlignAsync(datacenter, user, node, ApiException.InvalidState(F(Messages.CephRestart_Unknown, unread)));

        var run = new AlignRun();
        var inBefore = overview.Hosts.SelectMany(h => h.Osds).ToDictionary(o => o.Id, o => o.In);
        var steps = new List<JobStep>
        {
            AlignNooutStep(datacenter, user, node, run, AuditActions.CephAlign) with { Guard = true },
            new JobStep(F(Messages.CephAlign_Step_Packages, node, plan.From, plan.To),
                (context, token) => SiteShellAsync(datacenter, user, node, NodeSshCommand.CephUpgrade, null, context, token)) { Guard = true }
        };
        steps.AddRange(plan.Services.Select(service =>
            SafeRestartStep(datacenter, user, service, service.OsdId is { } id && inBefore.GetValueOrDefault(id, true), AuditActions.CephAlign) with { Guard = true }));
        steps.Add(AlignNooutEndStep(datacenter, user, node, run, AuditActions.CephAlign) with { Closing = true, Always = true });
        steps.Add(new JobStep(F(Messages.CephAlign_Step_Check, plan.To), async (context, token) =>
        {
            var failure = CephAlignRules.Verify(await ceph.GetOverviewAsync(datacenter.Id, true, token), node);
            if (failure is not null)
                throw ApiException.InvalidState(failure);
            await context.ReportAsync(F(Messages.CephAlign_Aligned, node, plan.To));
            return null;
        }) { Closing = true });

        var title = F(Messages.CephAlign_Title, node);
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(ToolIds.CephAlign, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    /// <summary>Align refused before launch: audited (the requested node and the reason), then the error.</summary>
    private async Task<ApiException> RefuseAlignAsync(DatacenterRecord datacenter, AppUser user, string node, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.CephAlign, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.CephAlign_Title), node), refusal.Message) });
        return refusal;
    }

    private JobStep AlignNooutStep(DatacenterRecord datacenter, AppUser user, string node, AlignRun run, string auditAction) =>
        new(Messages.CephAlign_Step_Noout, async (context, token) =>
        {
            var set = await NooutSetAsync(datacenter, token);
            if (set == true)
            {
                await context.ReportAsync(Messages.CephOsd_NooutAlready);
                return null;
            }

            if (set is null)
            {
                run.NooutUnknown = true;
                await context.ReportAsync(Messages.CephOsd_NooutUnreadable);
            }
            else
                run.NooutOwned = true;

            var upid = await WriteAsync(datacenter, user, auditAction, node, "noout = 1", w => w.PutAsync("cluster/ceph/flags/noout", [new("value", "1")], token));
            // Summary kept with the job: interrupted by an API restart, its noout is removed at startup (ClearLeftNooutAsync).
            if (run.NooutOwned)
                await context.ReportAsync(Messages.CephAlign_NooutSet);
            return upid;
        });

    private JobStep AlignNooutEndStep(DatacenterRecord datacenter, AppUser user, string node, AlignRun run, string auditAction) =>
        new(Messages.CephAlign_Step_NooutEnd, async (context, token) =>
        {
            if (!run.NooutOwned)
            {
                if (run.NooutUnknown)
                    context.Warn(Messages.CephOsd_NooutLeft);
                else
                    await context.ReportAsync(Messages.CephOsd_NooutAlready);
                return null;
            }

            var upid = await WriteAsync(datacenter, user, auditAction, node, "noout = 0", w => w.PutAsync("cluster/ceph/flags/noout", [new("value", "0")], token));
            await context.ReportAsync(Messages.Maintenance_NooutUnset);
            return upid;
        });

    public async Task ClearLeftNooutAsync(IReadOnlyList<JobDto> interrupted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(interrupted);
        await ForgetUnsetMarksAsync(interrupted, ct);
        foreach (var job in interrupted.Where(CephAlignRules.LeftNoout))
        {
            try
            {
                // Another Ceph job or a maintenance launched since startup: noout is theirs now, they manage it.
                if (Running(job.DatacenterId) is { } running)
                {
                    _Logger.LogWarning("noout laissé par le job {Job} interrompu : non retiré, « {Running} » tourne sur le datacenter", job.Id, running.Title);
                    continue;
                }

                var datacenter = await inventory.GetDatacenterAsync(job.DatacenterId, ct);
                if (await NooutSetAsync(datacenter, ct) is not { } set)
                {
                    _Logger.LogWarning("noout laissé par le job {Job} interrompu : Ceph illisible sur {Datacenter}, laissé (Santé)", job.Id, datacenter.Name);
                    continue;
                }

                if (set)
                    await UnsetLeftNooutAsync(datacenter, job, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logger.LogWarning(ex, "noout laissé par le job {Job} interrompu : non retiré (Santé)", job.Id);
            }
        }
    }

    /// <summary>
    ///     Maintenance cut around its noout order: Ceph does not have the flag, so the order never got there. Its mark is forgotten, a noout set later
    ///     by someone else will never be taken as the maintenance's.
    /// </summary>
    private async Task ForgetUnsetMarksAsync(IReadOnlyList<JobDto> interrupted, CancellationToken ct)
    {
        if (pauseMarks is null)
            return;
        foreach (var id in interrupted.Where(j => j.Tool == ToolIds.Maintenance).Select(j => j.DatacenterId).Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (await pauseMarks.NooutSetByWilcoAsync(id, ct) && await NooutSetAsync(await inventory.GetDatacenterAsync(id, ct), ct) == false)
                    await pauseMarks.ClearAsync(id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logger.LogWarning(ex, "Marque du noout de {Datacenter} non relue après l'interruption d'une maintenance", id);
            }
        }
    }

    /// <summary>Removal of the noout of an interrupted job, by the armed client, audited (success and failure) under the job's action and in its
    /// launcher's name.</summary>
    private async Task UnsetLeftNooutAsync(DatacenterRecord datacenter, JobDto job, CancellationToken ct)
    {
        var user = new AppUser(job.RequestedById ?? AppUser.System.Id, job.RequestedBy, [], null, job.CorrelationId);
        var action = job.Tool == ToolIds.CephAlign ? AuditActions.CephAlign : AuditActions.CephDaemonsRestart;
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Maint_Noout), 0, job.Title) };
        try
        {
            await clients.CreateWriter(datacenter, user).PutAsync("cluster/ceph/flags/noout", [new("value", "0")], ct);
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context);
            _Logger.LogInformation("noout laissé par le job {Job} interrompu : retiré sur {Datacenter}", job.Id, datacenter.Name);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }
    }

    /// <summary>
    ///     Service read again (Ceph view) until it is back and PGs are healthy (<see cref="CephAlignRules.IsBack" />,
    ///     <see cref="CephAlignRules.IsSettled" />),
    ///     at most for the delay of the "ceph.osd.retour" parameter: otherwise the step fails and what follows is not launched.
    /// </summary>
    private async Task WaitServiceBackAsync(DatacenterRecord datacenter, CephAlignService service, bool osdWasIn, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        while (true)
        {
            var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
            var mds = service.Kind == CephAlignKind.Mds ? await MdsListAsync(datacenter, service.Node, ct) : null;
            if (CephAlignRules.IsBack(overview, service, osdWasIn, mds) && CephAlignRules.IsSettled(overview))
                return;
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephAlign_NotBack, service.Name));
            await Task.Delay(poll, time, ct);
        }
    }
}
