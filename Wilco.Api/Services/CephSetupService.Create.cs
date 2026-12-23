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
///     "New pool" (no. 32·57) and "New CephFS" (no. 32·58 metadata server, 32·59 CephFS) of the Ceph page, through the Proxmox
///     API only (never the SSH key): request validated again against Ceph read again (<see cref="CephCreateRules" />), then a job where every
///     write goes through the armed client (veto), is audited on success as on failure and tracks its Proxmox task. A second CephFS is allowed.
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<CephCreatePlanDto> CreatePlanAsync(string datacenterId, CancellationToken ct) =>
        await CreatePlanAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct);

    public async Task<JobDto> CreatePoolAsync(string datacenterId, CephPoolCreateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProxmoxValidator.CephPoolCreate(request) is { } invalid)
            throw ApiException.Validation(invalid);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var plan = await CreatePlanAsync(datacenter, ct);
        var title = F(Messages.CephCreate_PoolTitle, request.Name);
        if (CephCreateRules.PoolErrors(request, plan).First is { } refusal)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephPoolCreate, title, ApiException.Validation(refusal));
        // Replicated pool: never on an erasure coding rule (Ceph would answer EINVAL after arming).
        var overview = await ceph.GetOverviewAsync(datacenter.Id, false, ct);
        if (request.CrushRule is { } rule && overview.CrushRules.FirstOrDefault(r => r.Name == rule) is { } known
            && CephManageRules.RuleTypeError(CephCrushTypes.Replicated, known) is { } wrongType)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephPoolCreate, title, ApiException.Validation(wrongType));
        // More copies than the rule can place (failure domains with OSDs in service): PGs "undersized" forever.
        if (CephCrushRuleRules.PlaceTooFew(request.Name, request.Size, request.CrushRule, overview.CrushRules, overview.CrushRoots) is { } tooFew)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephPoolCreate, title, ApiException.Validation(tooFew));
        var node = plan.Node!;
        var command = CephCreateRules.PoolCommand(request);
        List<JobStep> steps =
        [
            new(F(Messages.CephCreate_PoolStep, request.Name), async (context, token) =>
            {
                // A single copy is still allowed: the step says so plainly (the job carries it in its response), without refusal.
                if (CephCreateRules.SingleCopyWarning(request.Size, request.MinSize) is { } warning)
                    await context.ReportAsync(warning);
                return await WriteAsync(datacenter, user, AuditActions.CephPoolCreate, node, command,
                    w => w.PostAsync($"nodes/{node}/ceph/pool", CephCreateRules.PoolForm(request), token));
            })
        ];
        return await LaunchAsync(datacenterId, () => jobs.StartAsync(ToolIds.CephPoolCreate, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    public async Task<JobDto> CreateFsAsync(string datacenterId, CephFsCreateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProxmoxValidator.CephFsCreate(request) is { } invalid)
            throw ApiException.Validation(invalid);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var plan = await CreatePlanAsync(datacenter, ct);
        var title = F(Messages.CephCreate_FsTitle, request.Name);
        var created = request.MdsNodes.Distinct(StringComparer.Ordinal).ToList();
        if (CephCreateRules.FsErrors(request with { MdsNodes = created }, plan).First is { } refusal)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephFsCreate, title, ApiException.Validation(refusal));
        var node = plan.Node!;

        // MDS first, one per checked node (each created on its node); on failure, nothing more is launched.
        var steps = created.Select(mds => new JobStep(F(Messages.CephCreate_MdsStep, mds), token => WriteAsync(datacenter, user, AuditActions.CephMdsCreate, mds,
            F(Messages.CephCreate_MdsAudit, mds), w => w.PostAsync($"nodes/{mds}/ceph/mds/{Uri.EscapeDataString(mds)}", null, token))) { Guard = true }).ToList();
        if (created.Count > 0)
        {
            steps.Add(new JobStep(Messages.CephCreate_MdsWaitStep, async (context, token) =>
            {
                await WaitMdsAsync(datacenter, node, created, token);
                await context.ReportAsync(F(Messages.CephCreate_MdsReady, ObjectList.Block(created)));
                return null;
            }) { Guard = true });
        }

        // Proxmox creates the "nom_data" and "nom_metadata" pools, the CephFS and, if requested, its storage, in a single task.
        steps.Add(new JobStep(F(request.AddStorage ? Messages.CephCreate_FsStep : Messages.CephCreate_FsStepNoStorage, request.Name), async token =>
        {
            try
            {
                return await WriteAsync(datacenter, user, AuditActions.CephFsCreate, node, CephCreateRules.FsCommand(request),
                    w => w.PostAsync($"nodes/{node}/ceph/fs/{Uri.EscapeDataString(request.Name)}", CephCreateRules.FsForm(request), token));
            }
            catch (ApiException ex) when (created.Count > 0)
            {
                throw ApiException.InvalidState(F(Messages.CephCreate_FsFailedAfterMds, ex.Message));
            }
        }));
        return await LaunchAsync(datacenterId, () => jobs.StartAsync(ToolIds.CephFsCreate, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    /// <summary>Ceph read again, node that will execute, state of Ceph on each node, MDS, CephFS, rules and storages (nothing is modified).</summary>
    private async Task<CephCreatePlanDto> CreatePlanAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephSites_Unreadable);
        var node = overview.Node ?? throw ApiException.InvalidState(Messages.CephCreate_NoNode);
        var reader = clients.CreateReader(datacenter);
        var osdHosts = overview.Hosts.Where(h => h.Osds.Count > 0).Select(h => h.Name).ToHashSet(StringComparer.Ordinal);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        var states = await Task.WhenAll(nodes.Select(async n => new CephCreateNodeDto
        {
            Name = n.Name,
            State = n.Online ? await CephReader.NodeStateAsync(reader, n.Name, ct) : CephNodeState.Offline,
            HasOsds = osdHosts.Contains(n.Name)
        }));
        // MDS and CephFS unreadable: refusal (the API gives its reason) rather than a plan that would create extra servers.
        var mds = CephCreateParsers.Mds(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct));
        var fileSystems = CephCreateParsers.Names(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/fs", ct: ct));
        return new CephCreatePlanDto
        {
            Datacenter = datacenter.ToRef(),
            Node = node,
            Nodes = states,
            Pools = [.. overview.Pools.Select(p => p.Name)],
            Storages = await StorageIdsAsync(datacenter, reader, ct),
            CrushRules = await CrushRulesAsync(reader, node, overview, ct),
            Mds = mds,
            FileSystems = fileSystems
        };
    }

    /// <summary>CRUSH rules read (GET /ceph/rules); unreadable: those of the pools and the default rule.</summary>
    private static async Task<IReadOnlyList<string>> CrushRulesAsync(ProxmoxClient reader, string node, CephOverviewDto overview, CancellationToken ct)
    {
        try
        {
            if (CephCreateParsers.Names(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/rules", ct: ct)) is { Count: > 0 } rules)
                return rules;
        }
        catch (ApiException)
        {
            // Unreadable rules: those carried by the pools are enough to offer a choice.
        }

        return [.. overview.Pools.Select(p => p.CrushRule).OfType<string>().Append(CephCreateRules.DefaultRule).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Storage identifiers (GET /storage, right now); unreadable: those of the inventory.</summary>
    private async Task<IReadOnlyList<string>> StorageIdsAsync(DatacenterRecord datacenter, ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var listed = await reader.GetAsync<JsonElement>("storage", ct: ct);
            if (listed.ValueKind == JsonValueKind.Array)
                return [.. listed.EnumerateArray().Select(s => JsonRead.Text(JsonRead.Prop(s, "storage"))).OfType<string>().Distinct(StringComparer.Ordinal)];
        }
        catch (ApiException)
        {
            // Unreadable storage list (Datastore.Audit permission): the cached inventory, Proxmox will refuse a duplicate anyway.
        }

        return [.. (await inventory.GetStoragesAsync(datacenter, ct)).Select(s => s.Storage).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Waits for each created MDS to be "up:" (read again every few seconds); beyond the setting, the step fails and says so.</summary>
    private async Task WaitMdsAsync(DatacenterRecord datacenter, string node, IReadOnlyList<string> created, CancellationToken ct)
    {
        var seconds = Math.Max(1, settings.GetInteger(CephSettings.MdsWaitSeconds));
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(seconds);
        var poll = settings.PollInterval();
        var reader = clients.CreateReader(datacenter);
        while (true)
        {
            IReadOnlyList<string> missing;
            try
            {
                missing = CephCreateRules.MdsNotReady(created, CephCreateParsers.Mds(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct)));
            }
            catch (ApiException)
            {
                missing = created;
            }

            if (missing.Count == 0)
                return;
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephCreate_MdsWaitTimeout, seconds, ObjectList.Block(missing)));
            await Task.Delay(poll, time, ct);
        }
    }

    /// <summary>Refusal before any action, audited (failure) under the requested action.</summary>
    private async Task<ApiException> RefuseCreateAsync(DatacenterRecord datacenter, AppUser user, string action, string asked, ApiException refusal)
    {
        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(asked, refusal.Message) });
        return refusal;
    }
}
