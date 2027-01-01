using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "CRUSH rules" tab of the Ceph page (no. 32·76 create, 32·77 edit, 32·78 delete). The Proxmox API can only read
///     the rules: creating, removing and renaming go through the maintenance SSH key ("crush-rule-new", "crush-rule-rm",
///     "crush-rule-rename"; arming checked again, audit of success and failure by <see cref="NodeSshService" />), like the sites rule.
///     Every request is validated again against Ceph read again (<see cref="CephCrushRuleRules" />). "Edit" rebuilds the rule under a temporary
///     name,
///     moves its pools onto it one by one through the API (armed client, veto), waiting for Ceph to be clean in between, removes the old one then
///     renames the new one: a pool is never without a rule, and a failure leaves each pool on one or the other. Each sub-task is
///     blocking and each step a precondition: a failed step suspends the job ("Fixed, try again" resumes there), nothing else
///     is touched; each SSH step reads Ceph again (replayed or resumed by a new "Edit", it does not redo what is done).
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<JobDto> CreateCrushRuleAsync(string datacenterId, CephCrushRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, overview) = await CrushReadAsync(datacenterId, ct);
        var title = F(Messages.CephCrush_Title_Create, request.Name);
        if (CephCrushRuleRules.Errors(request, overview.CrushRules, overview.CrushRoots).First is { } refusal)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCrushRuleCreate, title, ApiException.Validation(refusal));
        var node = await CrushNodeAsync(datacenter, user, overview, AuditActions.CephCrushRuleCreate, title, NodeSshCommand.CrushRuleCreate, ct);
        var argument = CephCrushRuleRules.CreateArgument(request.Name, request)!;
        List<JobStep> steps =
        [
            new(F(Messages.CephCrush_Step_Create, request.Name),
                (context, token) => SiteShellAsync(datacenter, user, node, NodeSshCommand.CrushRuleCreate, argument, context, token))
        ];
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephCrushRuleCreate, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    public async Task<JobDto> EditCrushRuleAsync(string datacenterId, string rule, CephCrushRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, overview) = await CrushReadAsync(datacenterId, ct);
        var title = F(Messages.CephCrush_Title_Edit, rule);
        var current = overview.CrushRules.FirstOrDefault(r => r.Name == rule);
        var wanted = request with { Name = rule };
        var refusal = current is null
            ? F(Messages.CephCrush_Unknown, rule)
            : CephCrushRuleRules.EditRefusal(current, wanted, overview.CrushRules, overview.CrushRoots, overview.Pools);
        // Pools are going to move their data: healthy Ceph first (same reasons as the spread across sites).
        if (refusal is null && current!.Pools.Count > 0 && CephSiteRules.HealthReasons(overview) is { Count: > 0 } reasons)
            refusal = F(Messages.CephCrush_Unhealthy, ObjectList.Block(reasons));
        if (refusal is not null)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCrushRuleEdit, title, ApiException.Validation(refusal));
        var node = await CrushNodeAsync(datacenter, user, overview, AuditActions.CephCrushRuleEdit, title, NodeSshCommand.CrushRuleCreate, ct);
        var poolNode = overview.Node ?? node;
        var temp = CephCrushRuleRules.TempName(rule);
        // Never null here: EditBlock refuses a name (or a temporary name) outside the allowed form, Errors the fields.
        var create = CephCrushRuleRules.CreateArgument(temp, wanted)!;
        var rename = CephCrushRuleRules.RenameArgument(temp, rule)!;
        const string edit = AuditActions.CephCrushRuleEdit;
        var phases = new List<JobPhase>
        {
            JobPhase.Of(F(Messages.CephCrush_Phase_Create, temp),
            [
                new JobStep(F(Messages.CephCrush_Step_Create, temp),
                    (context, token) => CreateTempRuleAsync(datacenter, user, node, temp, create, wanted, context, token)) { Guard = true }
            ])
        };
        for (var i = 0; i < current!.Pools.Count; i++)
        {
            var pool = current.Pools[i];
            var label = F(Messages.CephCrush_Step_Pool, pool, temp);
            var move = new JobStep(label, token => WriteAsync(datacenter, user, edit, poolNode, label,
                w => w.PutAsync($"nodes/{poolNode}/ceph/pool/{Uri.EscapeDataString(pool)}", [new("crush_rule", temp)], token))) { Guard = true };
            // One pool per blocking sub-task: a failed switch or wait suspends the job, the next pool is not touched.
            phases.Add(JobPhase.Of(F(Messages.CephFix_Phase_Pool, pool), i < current.Pools.Count - 1 ? [move, WaitCleanStep(datacenter, pool)] : [move]));
        }

        phases.Add(JobPhase.Of(Messages.CephCrush_Phase_Finish,
        [
            new JobStep(F(Messages.CephCrush_Step_Remove, rule),
                (context, token) => RemoveOldRuleAsync(datacenter, user, node, rule, temp, context, token)) { Guard = true },
            new JobStep(F(Messages.CephCrush_Step_Rename, temp, rule),
                (context, token) => RenameTempRuleAsync(datacenter, user, node, rule, temp, rename, context, token)) { Guard = true }
        ]));
        return await LaunchAsync(datacenter.Id, () => jobs.StartPhasesAsync(ToolIds.CephCrushRuleEdit, title, datacenter, user, phases, OriginPath(datacenter)), ct);
    }

    /// <summary>Temporary rule: already there and identical to the request (resume, replayed step), kept; different: refused; otherwise created
    /// through the SSH key.</summary>
    private async Task<string?> CreateTempRuleAsync(DatacenterRecord datacenter, AppUser user, string node, string temp, string argument, CephCrushRuleRequest wanted,
        JobStepContext context, CancellationToken ct)
    {
        var now = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (now.CrushRules.FirstOrDefault(r => r.Name == temp) is { } left)
        {
            if (!CephCrushRuleRules.IsResumable(left, wanted))
                throw ApiException.InvalidState(F(Messages.CephCrush_TempLeft, temp, CephCrushRuleRules.Describe(left)));
            await context.ReportAsync(F(Messages.CephCrush_TempKept, temp));
            return null;
        }

        return await SiteShellAsync(datacenter, user, node, NodeSshCommand.CrushRuleCreate, argument, context, ct, AuditActions.CephCrushRuleEdit);
    }

    /// <summary>Old rule removed only if the temporary one exists and no pool is on the old one any more (Ceph read again); already removed:
    /// nothing.</summary>
    private async Task<string?> RemoveOldRuleAsync(DatacenterRecord datacenter, AppUser user, string node, string rule, string temp, JobStepContext context,
        CancellationToken ct)
    {
        var now = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!now.Available || now.CrushRules.All(r => r.Name != temp))
            throw ApiException.InvalidState(F(Messages.CephCrush_TempMissing, temp, rule));
        if (now.CrushRules.FirstOrDefault(r => r.Name == rule) is not { } old)
            return null;
        if (old.Pools.Count > 0)
            throw ApiException.InvalidState(F(Messages.CephCrush_StillUsed, rule, ObjectList.Block(old.Pools)));
        return await SiteShellAsync(datacenter, user, node, NodeSshCommand.CrushRuleRm, rule, context, ct, AuditActions.CephCrushRuleEdit);
    }

    /// <summary>Renaming; already done (replayed step: the rule carries its name and the temporary one no longer exists): nothing.</summary>
    private async Task<string?> RenameTempRuleAsync(DatacenterRecord datacenter, AppUser user, string node, string rule, string temp, string argument,
        JobStepContext context, CancellationToken ct)
    {
        var now = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (now.Available && now.CrushRules.Any(r => r.Name == rule) && now.CrushRules.All(r => r.Name != temp))
            return null;
        return await SiteShellAsync(datacenter, user, node, NodeSshCommand.CrushRuleRename, argument, context, ct, AuditActions.CephCrushRuleEdit);
    }

    public async Task<JobDto> DeleteCrushRuleAsync(string datacenterId, string rule, AppUser user, CancellationToken ct)
    {
        var (datacenter, overview) = await CrushReadAsync(datacenterId, ct);
        var title = F(Messages.CephCrush_Title_Delete, rule);
        var current = overview.CrushRules.FirstOrDefault(r => r.Name == rule);
        if ((current is null ? F(Messages.CephCrush_Unknown, rule) : CephCrushRuleRules.DeleteBlock(current)) is { } refusal)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCrushRuleDelete, title, ApiException.Validation(refusal));
        var node = await CrushNodeAsync(datacenter, user, overview, AuditActions.CephCrushRuleDelete, title, NodeSshCommand.CrushRuleRm, ct);
        List<JobStep> steps =
        [
            new(F(Messages.CephCrush_Step_Remove, rule), async (context, token) =>
            {
                // Read again right before: a pool may use the rule since the launch.
                var now = (await CrushReadAsync(datacenter.Id, token)).Overview.CrushRules.FirstOrDefault(r => r.Name == rule);
                if ((now is null ? F(Messages.CephCrush_Unknown, rule) : CephCrushRuleRules.DeleteBlock(now)) is { } block)
                    throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCrushRuleDelete, title, ApiException.InvalidState(block));
                return await SiteShellAsync(datacenter, user, node, NodeSshCommand.CrushRuleRm, rule, context, token);
            })
        ];
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephCrushRuleDelete, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    /// <summary>Ceph read again just now; CRUSH map or tree unreadable: refused (nothing is decided on an unknown map).</summary>
    private async Task<(DatacenterRecord Datacenter, CephOverviewDto Overview)> CrushReadAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephCrush_Unreadable);
        if (overview.CrushRules.Count == 0 || overview.CrushRoots.Count == 0)
            throw ApiException.InvalidState(Messages.CephCrush_Unreadable);
        return (datacenter, overview);
    }

    /// <summary>
    ///     Arming checked before anything (refusal audited), then the node that runs the command: the one that answered for Ceph if it has the SSH key,
    ///     otherwise the first Ceph node that has it; none: refused.
    /// </summary>
    private async Task<string> CrushNodeAsync(DatacenterRecord datacenter, AppUser user, CephOverviewDto overview, string action, string title,
        NodeSshCommand command, CancellationToken ct)
    {
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(action, null), ct);
            await clients.EnsureNodeCommandArmedAsync(datacenter, user, command, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseCreateAsync(datacenter, user, action, title, ex);
        }

        var bySsh = await OsdBySshAsync(datacenter, ct);
        var nodes = CephSiteRules.Nodes(overview.Hosts).Select(h => h.Name).Order(StringComparer.Ordinal).ToList();
        var candidates = overview.Node is { } first ? nodes.Prepend(first).Distinct(StringComparer.Ordinal) : nodes;
        return candidates.FirstOrDefault(bySsh)
               ?? throw await RefuseCreateAsync(datacenter, user, action, title, ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(nodes))));
    }
}
