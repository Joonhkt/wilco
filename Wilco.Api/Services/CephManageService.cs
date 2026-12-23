using System.Diagnostics;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Ceph page: Ceph log, "Edit the pool", "Destroy" a pool or a CephFS.</summary>
public interface ICephManageService
{
    /// <summary>Ceph log read on the node of the Ceph view (read only).</summary>
    Task<CephLogDto> LogAsync(string datacenterId, CancellationToken ct);

    /// <summary>"Edit the pool" (no. 3275): validated again against Ceph read again, PUT by the armed client, one job.</summary>
    Task<JobDto> EditPoolAsync(string datacenterId, string pool, CephPoolEditRequest request, AppUser user, CancellationToken ct);

    /// <summary>What destroying the pool or the CephFS would take with it and what prevents it (read only).</summary>
    Task<CephDestroyPlanDto> DestroyPlanAsync(string datacenterId, string name, bool fileSystem, CancellationToken ct);

    /// <summary>"Destroy" (no. 3273 pool, 3274 CephFS): name typed again, plan read again, destruction allowed for the time of the action then
    /// removed, one job.</summary>
    Task<JobDto> DestroyAsync(string datacenterId, string name, bool fileSystem, CephDestroyRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Actions of the Ceph page through the Proxmox API (armed client, veto, audit of success and failure, task tracked); only Ceph's "destruction
///     allowed" (mon_allow_pool_delete), which the API cannot set, goes through the SSH key ("ceph-pool-delete"): set
///     just before the destruction, removed by a step that runs even after a failure. A destruction is refused as long as a VM has
///     a disk on the pool, a storage declares the CephFS, or the name is not typed again. Rules: <see cref="CephManageRules" />.
/// </summary>
internal sealed class CephManageService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ICephService ceph,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    IStorageEditService storages,
    NodeSshService ssh,
    ILogger<CephManageService> logger) : ICephManageService
{
    public async Task<CephLogDto> LogAsync(string datacenterId, CancellationToken ct)
    {
        var (datacenter, overview) = await OverviewAsync(datacenterId, ct);
        var node = overview.Node!;
        var max = (int)Math.Clamp(settings.GetInteger(CephSettings.LogLines), 1, 500);
        // DBG lines (pgmap) arrive every 1 to 2 s, a useful line every few minutes on a quiet cluster: forty times
        // more read than shown, at most 5000. Proxmox reads from the START of the file without "start": the total (one line) gives the starting
        // rank of the last lines (without it, the log could show hours of delay).
        var window = Math.Min(max * 40, 5000);
        var reader = clients.CreateReader(datacenter);
        var path = $"nodes/{node}/ceph/log";
        var count = await reader.GetEnvelopeAsync($"{path}?limit=1", ct);
        var total = count.ValueKind == JsonValueKind.Object && count.TryGetProperty("total", out var t) && t.TryGetInt32(out var n) ? n : 0;
        var query = new Dictionary<string, string?>
        {
            ["start"] = Math.Max(0, total - window).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["limit"] = window.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var lines = await reader.GetAsync<JsonElement>(path, query, ct);
        return new CephLogDto { Node = node, Lines = CephManageRules.ParseLog(lines, max) };
    }

    public async Task<JobDto> EditPoolAsync(string datacenterId, string pool, CephPoolEditRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, overview) = await OverviewAsync(datacenterId, ct);
        EnsureIdle(datacenter.Id);
        var title = F(Messages.CephPoolEdit_Title, pool);
        var current = overview.Pools.FirstOrDefault(p => p.Name == pool);
        // Wanted rule: it must be in the CRUSH map read again.
        var unknownRule = request.CrushRule is { } wanted && overview.CrushRules.Count > 0 && overview.CrushRules.All(r => r.Name != wanted)
            ? F(Messages.CephCrush_Unknown, wanted)
            : null;
        // Rule of another type than the pool, or too narrow for its copies (new rule, or copies increased): refused before any write.
        var ruleChanges = request.CrushRule is { } changed && changed != current?.CrushRule;
        var target = overview.CrushRules.FirstOrDefault(r => r.Name == (request.CrushRule ?? current?.CrushRule));
        var wrongType = ruleChanges ? CephManageRules.RuleTypeError(current?.Type, target) : null;
        var tooFew = current is not null && target is not null && (ruleChanges || request.Size > current.Size)
                     && CephCrushRuleRules.MaxCopies(target, overview.CrushRoots) is { } max && request.Size > max
            ? F(Messages.CephCrush_TooFew, max, CephCrushRuleRules.LevelName(target.Domain), target.Root,
                ObjectList.Block([F(Messages.CephCrush_PoolCopies, pool, request.Size)]))
            : null;
        // New rule: all the pool's data moves; healthy Ceph first, as with "Edit a CRUSH rule".
        var unhealthy = ruleChanges && CephSiteRules.HealthReasons(overview) is { Count: > 0 } reasons
            ? F(Messages.CephCrush_Unhealthy, ObjectList.Block(reasons))
            : null;
        if ((current is null ? F(Messages.CephDestroy_Unknown, pool) : CephManageRules.EditError(request, current) ?? unknownRule ?? wrongType ?? tooFew ?? unhealthy) is { } error)
            throw await RefuseAsync(datacenter, user, AuditActions.CephPoolEdit, title, ApiException.Validation(error));
        var node = overview.Node!;
        var change = CephManageRules.Describe(request, current!);
        var form = CephManageRules.Form(request, current!);
        JobStep[] steps =
        [
            new(F(Messages.CephPoolEdit_Step, pool, change), async (context, token) =>
            {
                if (CephCreateRules.SingleCopyWarning(request.Size, request.MinSize) is { } warning)
                    await context.ReportAsync(warning);
                return await WriteAsync(datacenter, user, AuditActions.CephPoolEdit, node, $"{pool} : {change}",
                    w => w.PutAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(pool)}", form, token));
            })
        ];
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephPoolEdit, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    public async Task<CephDestroyPlanDto> DestroyPlanAsync(string datacenterId, string name, bool fileSystem, CancellationToken ct)
    {
        var (datacenter, overview) = await OverviewAsync(datacenterId, ct);
        return await PlanAsync(datacenter, overview, name, fileSystem, ct);
    }

    public async Task<JobDto> DestroyAsync(string datacenterId, string name, bool fileSystem, CephDestroyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var action = fileSystem ? AuditActions.CephFsDestroy : AuditActions.CephPoolDestroy;
        var (datacenter, overview) = await OverviewAsync(datacenterId, ct);
        var title = F(fileSystem ? Messages.CephDestroy_FsTitle : Messages.CephDestroy_PoolTitle, name);
        EnsureIdle(datacenter.Id);
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, ct);
            await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.CephPoolDelete, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(datacenter, user, action, title, ex);
        }

        // Plan read again just now: a VM or a storage that appeared since the window stops everything.
        var plan = await PlanAsync(datacenter, overview, name, fileSystem, ct);
        if (CephManageRules.Refusal(plan, request) is { } refusal)
            throw await RefuseAsync(datacenter, user, action, title, ApiException.Validation(refusal));
        var node = overview.Node!;
        var steps = new List<JobStep>();
        if (fileSystem)
        {
            // The CephFS metadata servers first (Proxmox refuses a served CephFS); a failed stop stops everything.
            var mdsHosts = await MdsHostsAsync(datacenter, node, ct);
            steps.AddRange(plan.Mds.Select(mds => new JobStep(F(Messages.CephDestroy_MdsStep, mds), token => WriteAsync(datacenter, user, action,
                mdsHosts.GetValueOrDefault(mds, node), F(Messages.CephDestroy_MdsStep, mds), w => w.PostAsync($"nodes/{mdsHosts.GetValueOrDefault(mds, node)}/ceph/stop",
                    [new("service", $"mds.{mds}")], token))) { Guard = true }));
        }

        steps.Add(new JobStep(Messages.CephDestroy_AllowStep, (context, token) => FlagAsync(datacenter, user, node, true, name, context, token)) { Guard = true });
        steps.Add(fileSystem
            ? new JobStep(F(Messages.CephDestroy_FsStep, name), token => WriteAsync(datacenter, user, action, node, $"CephFS {name} ({string.Join(", ", plan.Pools)})",
                w => w.DeleteAsync($"nodes/{node}/ceph/fs/{Uri.EscapeDataString(name)}",
                    new Dictionary<string, string?> { ["remove-pools"] = "1", ["remove-storages"] = "0" }, token))) { Guard = true }
            : new JobStep(F(Messages.CephDestroy_PoolStep, name), token => WriteAsync(datacenter, user, action, node,
                plan.Storages.Count > 0 ? $"pool {name} ; stockages {string.Join(", ", plan.Storages)}" : $"pool {name}",
                w => w.DeleteAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(name)}",
                    new Dictionary<string, string?> { ["remove_storages"] = plan.Storages.Count > 0 ? "1" : "0" }, token))) { Guard = true });
        // Removed even after a failure: destruction never stays allowed.
        steps.Add(new JobStep(Messages.CephDestroy_DisallowStep, (context, token) => FlagAsync(datacenter, user, node, false, name, context, token))
            { Closing = true, Always = true });
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(fileSystem ? ToolIds.CephFsDestroy : ToolIds.CephPoolDestroy, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    /// <summary>Pools, storages that use them (GET /storage), VMs that have a disk on these storages, metadata servers, refusals.</summary>
    private async Task<CephDestroyPlanDto> PlanAsync(DatacenterRecord datacenter, CephOverviewDto overview, string name, bool fileSystem, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var node = overview.Node!;
        var fileSystems = await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/fs", ct: ct);
        var fsList = fileSystems.ValueKind == JsonValueKind.Array
            ? fileSystems.EnumerateArray().Select(f => (Name: JsonRead.Str(f, "name") ?? "", Data: JsonRead.Str(f, "data_pool"), Metadata: JsonRead.Str(f, "metadata_pool"))).ToList()
            : [];
        var config = await reader.GetAsync<JsonElement>("storage", ct: ct);
        var declared = config.ValueKind == JsonValueKind.Array ? config.EnumerateArray().Select(PveJson.TextMap).ToList() : [];
        if (fileSystem)
        {
            var fs = fsList.FirstOrDefault(f => f.Name == name);
            if (fs.Name.Length == 0)
                return new CephDestroyPlanDto { Name = name, FileSystem = true, Refusal = F(Messages.CephDestroy_Unknown, name) };
            // A CephFS storage without "fs-name" refers to the default CephFS: counted if there is only one.
            var users = declared.Where(s => s.GetValueOrDefault("type") == "cephfs"
                                            && (s.GetValueOrDefault("fs-name") ?? (fsList.Count == 1 ? name : null)) == name)
                .Select(s => s.GetValueOrDefault("storage") ?? "").ToList();
            var pools = new[] { fs.Data, fs.Metadata }.OfType<string>().ToList();
            var mds = CephCreateParsers.Mds(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct)).Select(m => m.Name).ToList();
            return new CephDestroyPlanDto
            {
                Name = name, FileSystem = true, Pools = pools, Storages = users, Mds = mds,
                BytesUsed = overview.Pools.Where(p => pools.Contains(p.Name)).Sum(CephPoolRules.NetUsed),
                Refusal = CephManageRules.FsRefusal(name, users, fsList.Count - 1)
            };
        }

        var pool = overview.Pools.FirstOrDefault(p => p.Name == name);
        // Erasure-coded pool: the storage carries pool=<metadata> and data-pool=<data>; the VM disks are in the second.
        var rbd = declared.Where(s => s.GetValueOrDefault("type") == "rbd"
                                      && ((s.GetValueOrDefault("pool") ?? "rbd") == name || s.GetValueOrDefault("data-pool") == name))
            .Select(s => s.GetValueOrDefault("storage") ?? "").Where(s => s.Length > 0).ToList();
        var vms = new List<string>();
        foreach (var storage in rbd)
            vms.AddRange((await storages.GetRemovalAsync(datacenter.Id, storage, ct)).Uses.Select(u => u.Name));
        vms = [.. vms.Distinct(StringComparer.Ordinal)];
        var fsPools = fsList.SelectMany(f => new[] { f.Data, f.Metadata }).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new CephDestroyPlanDto
        {
            Name = name, Pools = [name], Storages = rbd, Vms = vms, BytesUsed = pool is null ? 0 : CephPoolRules.NetUsed(pool),
            Refusal = CephManageRules.PoolRefusal(name, pool, fsPools, vms)
        };
    }

    /// <summary>"ceph-pool-delete 1|0" through the SSH key (arming checked again, audit by <see cref="NodeSshService" />); a failure stops the
    /// job.</summary>
    private async Task<string?> FlagAsync(DatacenterRecord datacenter, AppUser user, string node, bool allow, string name, JobStepContext context,
        CancellationToken ct)
    {
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephPoolDelete, user, lines => context.AppendOutputAsync(lines), ct, allow ? "1" : "0",
            auditDetails: F(Messages.CephDestroy_Flag, allow ? $"oui ({name})" : $"non ({name})"));
        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.CephDestroy_FlagFailed, node, run.Error ?? run.Tail ?? ""));
        return null;
    }

    /// <summary>Host of each metadata server (GET …/ceph/mds): the stop is requested from its node.</summary>
    private async Task<Dictionary<string, string>> MdsHostsAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var list = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct);
        return list.ValueKind != JsonValueKind.Array
            ? []
            : list.EnumerateArray().Where(m => JsonRead.Str(m, "name") is not null && JsonRead.Str(m, "host") is not null)
                .GroupBy(m => JsonRead.Str(m, "name")!).ToDictionary(g => g.Key, g => JsonRead.Str(g.First(), "host")!, StringComparer.Ordinal);
    }

    private async Task<(DatacenterRecord Datacenter, CephOverviewDto Overview)> OverviewAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available || overview.Node is null)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephDestroy_NoNode);
        return (datacenter, overview);
    }

    private void EnsureIdle(string datacenterId)
    {
        if (CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenterId) is { } running)
            throw ApiException.Conflict(F(Messages.Ceph_Busy, running.Title), JobRules.PagePath(running.Id));
    }

    /// <summary>"Already running" checked again then launch, behind the gate of Ceph jobs: two simultaneous requests do not both get through.</summary>
    private async Task<JobDto> LaunchAsync(string datacenterId, Func<Task<JobDto>> start, CancellationToken ct)
    {
        await CephSetupService.LaunchGate.WaitAsync(ct);
        try
        {
            EnsureIdle(datacenterId);
            return await start();
        }
        finally
        {
            CephSetupService.LaunchGate.Release();
        }
    }

    /// <summary>Write by the armed client (veto), audited on success and on failure; the Proxmox task is tracked, the job waits for it to end.</summary>
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string node, string details, Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, $"{node} : {details}", user);
            inventory.Invalidate(datacenter.Id);
            logger.LogInformation("Ceph de {Datacenter} : {Action} par {User} ({Details})", datacenter.Name, action, user.Email, details);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context.Failed(ex.Message));
            throw;
        }
    }

    private async Task<ApiException> RefuseAsync(DatacenterRecord datacenter, AppUser user, string action, string asked, ApiException refusal)
    {
        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(asked, refusal.Message) });
        return refusal;
    }

    private static string OriginPath(DatacenterRecord datacenter) => $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}/ceph";
}
