using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Ceph actions of Health ("Set up"): take out an OSD until the disk is removed, reintegrate it, spread a pool across sites.</summary>
internal sealed partial class CephSetupService
{
    public async Task<JobDto> TakeOutOsdAsync(string datacenterId, int osdId, AppUser user, CancellationToken ct)
    {
        EnsureIdle(datacenterId);
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var name = CephSetupRules.OsdName(osdId);
        var title = F(Messages.CephFix_Title_TakeOut, name, target.Node);
        await EnsureConsistentAsync(target.Datacenter, CephGesture.Osd, false, user, title, ct);
        // Invariant: never two OSDs out if redundancy does not allow it (size and min_size of each pool, read just now).
        if (CephHealthFixRules.OutRefusal(target.Overview.Pools, target.Overview.Hosts.SelectMany(h => h.Osds), osdId) is { } refusal)
            throw await RefuseAsync(target.Datacenter, user, title, ApiException.InvalidState(refusal));
        // As with "Remove": no taking out under a flag that blocks recovery (norebalance, nobackfill, norecover), nor if the other
        // OSDs would exceed nearfull once this one is out; otherwise the job would wait for hours without anything draining.
        var (info, _, _) = await ReadOsdAsync(target, ct);
        if (info.RemoveReasons.Count > 0)
            throw await RefuseAsync(target.Datacenter, user, title,
                ApiException.InvalidState(F(Messages.CephFix_TakeOutRefused, string.Join(Words.Semicolon, info.RemoveReasons))));

        var run = new OsdRun(osdId, target.Osd.In);
        var step = new OsdStepArgs(target, user, null, run);
        var drained = false;
        // Take out, wait for the recovery ("safe to destroy" according to Ceph), then "you can remove the disk". Never a destruction here:
        // it remains an action checked by hand (Remove, name typed again). Recovery failed or interrupted: the OSD takes its place back (in).
        List<JobStep> steps =
        [
            OutStep(step) with { Guard = true },
            WaitSafeStep(step) with { Guard = true },
            new(F(Messages.CephFix_Step_Notice, name), async (context, _) =>
            {
                drained = true;
                await context.ReportAsync(F(Messages.CephFix_DiskReady, name, target.Node));
                return null;
            }) { Guard = true },
            new(F(Messages.CephOsd_Step_BackIn, name), async (context, token) =>
            {
                if (drained || !run.OutAttempted || !run.WasIn)
                {
                    await context.ReportAsync(Messages.CephOsd_BackInNotNeeded);
                    return null;
                }

                await OsdWriteAsync(step, F(Messages.CephOsd_Step_BackIn, name), w => w.PostAsync($"nodes/{step.Node}/ceph/osd/{step.Id}/in", null, token));
                await context.ReportAsync(F(Messages.CephOsd_BackIn, name));
                return null;
            }) { Closing = true, Always = true }
        ];
        return await LaunchAsync(datacenterId, () => jobs.StartAsync(ToolIds.CephOsd, title, target.Datacenter, user, steps, 1,
            OriginPath(target.Datacenter)), ct);
    }

    public async Task<JobDto> BackInOsdAsync(string datacenterId, int osdId, AppUser user, CancellationToken ct)
    {
        EnsureIdle(datacenterId);
        var target = await FindOsdAsync(datacenterId, osdId, ct);
        var name = CephSetupRules.OsdName(osdId);
        var title = F(Messages.CephFix_Title_BackIn, name, target.Node);
        // Only a running OSD: a stopped OSD put back "in" would be taken out again by Ceph.
        if (!target.Osd.Up || target.Osd.In)
            throw await RefuseAsync(target.Datacenter, user, title, ApiException.InvalidState(F(Messages.CephFix_BackInRefused, name)));
        var step = new OsdStepArgs(target, user, null, new OsdRun(osdId, false));
        List<JobStep> steps =
        [
            new(F(Messages.CephOsd_Step_BackIn, name), token =>
                OsdWriteAsync(step, F(Messages.CephOsd_Step_BackIn, name), w => w.PostAsync($"nodes/{step.Node}/ceph/osd/{step.Id}/in", null, token)))
        ];
        return await LaunchAsync(datacenterId, () => jobs.StartAsync(ToolIds.CephOsd, title, target.Datacenter, user, steps, 1,
            OriginPath(target.Datacenter)), ct);
    }

    public async Task<JobDto> SetRedundancyAsync(string datacenterId, IReadOnlyList<string> pools, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pools);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenterId, true, ct);
        var title = F(Messages.CephFix_Title_Redundancy, string.Join(", ", pools));
        // Read just now: only the pools still with one copy are changed, and only if three nodes carry OSDs.
        var targets = CephHealthFixRules.NoRedundancy(overview.Pools).Where(p => pools.Contains(p.Name, StringComparer.Ordinal)).ToList();
        if (targets.Count == 0)
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(Messages.CephFix_Cause_RedundancyNone));
        if (CephHealthFixRules.RedundancyRefusal(overview, targets) is { } refusal)
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(refusal));
        var node = overview.Node ?? (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).FirstOrDefault()
            ?? throw ApiException.InvalidState(Messages.CephSites_Unreadable);
        // min_size stays at 1 while Ceph copies: at 2 straight away, the pool (a single copy) would stop serving its VMs until the copies exist.
        var phases = targets.Select(p => JobPhase.Of(F(Messages.CephFix_Phase_Pool, p.Name),
        [
            CopiesStep(p.Name, F(Messages.CephFix_Step_RedundancySize, p.Name),
                [new("size", CephHealthFixRules.RedundantSize.ToString(CultureInfo.InvariantCulture)), new("min_size", "1")]) with { Guard = true },
            RedundancyWaitStep(datacenter, p.Name) with { Guard = true },
            CopiesStep(p.Name, F(Messages.CephFix_Step_RedundancyMin, p.Name),
                [new("min_size", CephHealthFixRules.RedundantMinSize.ToString(CultureInfo.InvariantCulture))])
        ])).ToList();
        return await LaunchAsync(datacenterId, () => jobs.StartPhasesAsync(ToolIds.CephOsd, title, datacenter, user, phases, OriginPath(datacenter)), ct);

        JobStep CopiesStep(string pool, string label, IReadOnlyList<KeyValuePair<string, string?>> form) =>
            new(label, token => WriteAsync(datacenter, user, AuditActions.CephPool, node, label,
                w => w.PutAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(pool)}", form, token)));
    }

    /// <summary>Wait for the copies; if it stops, the pool is left at min_size 1 and the message says what remains to be done.</summary>
    private JobStep RedundancyWaitStep(DatacenterRecord datacenter, string pool)
    {
        var wait = WaitCleanStep(datacenter, pool);
        return wait with
        {
            Run = async (context, token) =>
            {
                try
                {
                    return await wait.Run!(context, token);
                }
                catch (ApiException stopped)
                {
                    throw ApiException.InvalidState(F(Messages.CephFix_RedundancyMinLeft, stopped.Message, pool));
                }
            }
        };
    }

    public async Task<JobDto> SpreadPoolsAsync(string datacenterId, bool oneByOne, AppUser user, CancellationToken ct)
    {
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenterId, true, ct);
        // Plan read just now: pools that do not spread, targeted rule (existing or from the application), refusal when it is not safe.
        var plan = CephSiteRules.SpreadPlan(overview.Hosts, overview.Pools);
        var title = plan.Pools is [var only] ? F(Messages.CephFix_Title_Spread, only.Pool) : F(Messages.CephFix_Title_SpreadAll, plan.Pools.Count);
        if (CephSiteRules.SpreadRefusal(overview, plan) is { } refusal)
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(refusal));
        var nodes = CephSiteRules.Nodes(overview.Hosts).Select(h => h.Name).Order(StringComparer.Ordinal).ToList();
        string? ruleNode = null;
        if (plan.RulesToCreate.Count > 0)
        {
            // Rule created by the maintenance script (SSH key, root), at the site level of the map.
            var bySsh = await OsdBySshAsync(datacenter, ct);
            ruleNode = nodes.FirstOrDefault(bySsh)
                ?? throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(nodes))));
        }

        var poolNode = ruleNode ?? overview.Node ?? nodes.FirstOrDefault() ?? throw ApiException.InvalidState(Messages.CephSites_Unreadable);
        var phases = new List<JobPhase>();
        if (plan.RulesToCreate.Count > 0)
            phases.Add(JobPhase.Of(Messages.CephSites_Phase_Pools, plan.RulesToCreate.Select(rule => new JobStep(F(Messages.CephSites_Step_Rule, rule),
                (context, token) => SiteShellAsync(datacenter, user, ruleNode!, NodeSshCommand.CrushRule, NodeSshRules.CrushRuleArgument(rule)!, context, token))).ToList()));
        var steps = plan.Pools.Select(p => SpreadStep(datacenter, user, poolNode, p, overview.Pools.First(x => x.Name == p.Pool))).ToList();
        if (oneByOne)
        {
            // One pool at a time: its rule, then the wait for Ceph to be clean (PGs active+clean) before the next one; a failed wait stops there.
            for (var i = 0; i < steps.Count; i++)
                phases.Add(JobPhase.Of(F(Messages.CephFix_Phase_Pool, plan.Pools[i].Pool),
                    i < steps.Count - 1 ? [steps[i], WaitCleanStep(datacenter, plan.Pools[i].Pool)] : [steps[i]]));
        }
        else
            phases.Add(JobPhase.Of(Messages.CephSites_Phase_Pools, steps));

        return await LaunchAsync(datacenterId, () => jobs.StartPhasesAsync(ToolIds.CephSites, title, datacenter, user, phases, OriginPath(datacenter)), ct);
    }

    /// <summary>Rule (and copies if they change) of a pool, through the Proxmox API (arming veto), audited.</summary>
    private JobStep SpreadStep(DatacenterRecord datacenter, AppUser user, string node, CephPoolSpread spread, CephPoolDto pool)
    {
        var label = F(Messages.CephSites_Step_Pool, spread.Pool, spread.Rule, spread.Size, spread.MinSize);
        List<KeyValuePair<string, string?>> form = [new("crush_rule", spread.Rule)];
        if (pool.Size != spread.Size || pool.MinSize != spread.MinSize)
            form.AddRange([new("size", spread.Size.ToString(CultureInfo.InvariantCulture)), new("min_size", spread.MinSize.ToString(CultureInfo.InvariantCulture))]);
        return new JobStep(label, token => WriteAsync(datacenter, user, AuditActions.CephSites, node, label,
            w => w.PutAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(spread.Pool)}", form, token)));
    }

    private JobStep WaitCleanStep(DatacenterRecord datacenter, string pool)
    {
        var hours = Math.Max(1, settings.GetInteger(CephSettings.SpreadWaitHours));
        var settle = TimeSpan.FromSeconds(Math.Max(10, settings.GetInteger(CephSettings.SpreadSettleSeconds)));
        return new JobStep(F(Messages.CephFix_Step_WaitClean, pool), (context, token) => WaitCleanAsync(datacenter, pool, hours, settle, context, token))
        {
            MaxDuration = TimeSpan.FromHours(hours + 1)
        };
    }

    /// <summary>
    ///     Waits for Ceph to be clean (PGs active+clean, OSDs in service) after the spread of a pool, never on a false "clean" read before
    ///     Ceph has taken the rule into account (<see cref="CephSiteRules.SpreadWait" />); HEALTH_ERR, inactive PGs or timeout exceeded: the step fails.
    /// </summary>
    private async Task<string?> WaitCleanAsync(DatacenterRecord datacenter, string pool, long hours, TimeSpan settle, JobStepContext context, CancellationToken ct)
    {
        var start = time.GetUtcNow();
        var deadline = start + TimeSpan.FromHours(hours);
        var poll = settings.PollInterval();
        var seenMoving = false;
        DateTimeOffset? inactiveSince = null;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Interrupted);
        while (true)
        {
            await Task.Delay(poll, time, wait.Token);
            var overview = await ceph.GetOverviewAsync(datacenter.Id, true, wait.Token);
            var now = time.GetUtcNow();
            var read = CephSiteRules.SpreadWait(overview, seenMoving, now - inactiveSince, now - start, settle);
            inactiveSince = read.Inactive ? inactiveSince ?? now : null;
            switch (read.State)
            {
                case CephSpreadWaitState.Clean:
                    await context.ReportAsync(F(Messages.CephFix_Clean, pool));
                    return null;
                case CephSpreadWaitState.Stop:
                    throw ApiException.InvalidState(F(Messages.CephSpread_Stopped, pool, read.Why));
                case CephSpreadWaitState.Moving:
                    seenMoving = true;
                    break;
            }

            await context.ReportAsync(F(Messages.CephFix_NotCleanYet, pool, read.Why));
            if (now >= deadline)
                throw ApiException.InvalidState(F(Messages.CephFix_CleanTimeout, pool, hours));
        }
    }
}
