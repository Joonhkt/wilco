using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Entities.Constants;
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

    /// <summary>
    ///     API startup: destructions cut by the restart (<see cref="CephManageRules.LeftAllowed" />). "Destruction allowed" is withdrawn, and the
    ///     metadata servers they stopped are started again if the CephFS is still there; audited, in the launcher's name. Refused (a
    ///     production is no longer armed after a restart) or unreadable: left, and Health says it (<see cref="DestroyLeftAllowedAsync" />). Never throws.
    /// </summary>
    Task ClearInterruptedDestroyAsync(IReadOnlyList<JobDto> interrupted, CancellationToken ct);

    /// <summary>"Destruction allowed" still set in Ceph while no Ceph job runs on this datacenter; false without Ceph. Unreadable: the error of Proxmox.</summary>
    Task<bool> DestroyLeftAllowedAsync(string datacenterId, CancellationToken ct);

    /// <summary>"Destruction allowed" withdrawn (arming, audit), refused during a Ceph job.</summary>
    Task ForbidDestroyAsync(string datacenterId, AppUser user, CancellationToken ct);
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
    IDatacenterRepository datacenters,
    IAccessContext access,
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
        // Minimum to write raised while copies are missing: the groups below it would stop.
        var copying = request.MinSize > current?.MinSize && CephSiteRules.HealthReasons(overview) is { Count: > 0 } missing
            ? F(Messages.CephPoolEdit_MinUnhealthy, ObjectList.Block(missing))
            : null;
        if ((current is null ? F(Messages.CephDestroy_Unknown, pool)
                : CephManageRules.EditError(request, current) ?? unknownRule ?? wrongType ?? tooFew ?? unhealthy ?? copying) is { } error)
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
        return await PlanAsync(datacenter, overview, name, fileSystem, access.Scope(Capabilities.Infrastructure), ct);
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
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(action, null), ct);
            await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.CephPoolDelete, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(datacenter, user, action, title, ex);
        }

        // Plan read again just now: a VM or a storage that appeared since the window stops everything.
        var read = access.Scope(Capabilities.Infrastructure);
        var plan = await PlanAsync(datacenter, overview, name, fileSystem, read, ct);
        if (CephManageRules.Refusal(plan, request) is { } refusal)
            throw await RefuseAsync(datacenter, user, action, title, ApiException.Validation(refusal));
        var node = overview.Node!;
        // The job may have waited: before anything is stopped, then right before the destruction, the plan is the one the person confirmed.
        async Task EnsureUnchangedAsync(CancellationToken token)
        {
            var again = await PlanAsync(datacenter, (await OverviewAsync(datacenter.Id, token)).Overview, name, fileSystem, read, token);
            if ((CephManageRules.Refusal(again, request) ?? (CephManageRules.Grown(plan, again) ? F(Messages.CephDestroy_Changed, name) : null)) is { } changed)
                throw await RefuseAsync(datacenter, user, action, title, ApiException.Validation(changed));
        }

        var steps = new List<JobStep>
        {
            new(Messages.CephDestroy_CheckStep, async token =>
            {
                await EnsureUnchangedAsync(token);
                return null;
            }) { Guard = true }
        };
        var mdsHosts = fileSystem ? await MdsHostsAsync(datacenter, node, ct) : [];
        var stopped = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        if (fileSystem)
        {
            // The CephFS metadata servers first (Proxmox refuses a served CephFS); a failed stop stops everything.
            steps.AddRange(plan.Mds.Select(mds => new JobStep(F(Messages.CephDestroy_MdsStep, mds), token =>
            {
                stopped[mds] = true;
                return MdsAsync(datacenter, user, action, mdsHosts.GetValueOrDefault(mds, node), mds, false, token);
            }) { Guard = true }));
        }

        steps.Add(new JobStep(Messages.CephDestroy_AllowStep, (context, token) => FlagAsync(datacenter, user, node, true, name, context, token)) { Guard = true });
        steps.Add(fileSystem
            ? new JobStep(F(Messages.CephDestroy_FsStep, name), async token =>
            {
                await EnsureUnchangedAsync(token);
                return await WriteAsync(datacenter, user, action, node, $"CephFS {name} ({string.Join(", ", plan.Pools)})",
                    w => w.DeleteAsync($"nodes/{node}/ceph/fs/{Uri.EscapeDataString(name)}",
                        new Dictionary<string, string?> { ["remove-pools"] = "1", ["remove-storages"] = "0" }, token));
            }) { Guard = true }
            : new JobStep(F(Messages.CephDestroy_PoolStep, name), async token =>
            {
                await EnsureUnchangedAsync(token);
                return await WriteAsync(datacenter, user, action, node,
                    plan.Storages.Count > 0 ? $"pool {name} ; stockages {string.Join(", ", plan.Storages)}" : $"pool {name}",
                    w => w.DeleteAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(name)}",
                        new Dictionary<string, string?> { ["remove_storages"] = plan.Storages.Count > 0 ? "1" : "0" }, token));
            }) { Guard = true });
        // Removed even after a failure: destruction never stays allowed.
        steps.Add(new JobStep(Messages.CephDestroy_DisallowStep, (context, token) => FlagAsync(datacenter, user, node, false, name, context, token))
            { Closing = true, Always = true });
        // CephFS still there (refused, failed, "Stop"): never left without its servers, every mount would hang.
        steps.AddRange((fileSystem ? plan.Mds : []).Select(mds => new JobStep(F(Messages.CephDestroy_MdsBackStep, mds), async (context, token) =>
        {
            if (stopped.ContainsKey(mds) && await FsExistsAsync(datacenter, node, name, token))
                return await MdsAsync(datacenter, user, action, mdsHosts.GetValueOrDefault(mds, node), mds, true, token);
            await context.ReportAsync(Messages.CephDestroy_MdsBackNothing);
            return null;
        }) { Closing = true, Always = true }));
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(fileSystem ? ToolIds.CephFsDestroy : ToolIds.CephPoolDestroy, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    public async Task ClearInterruptedDestroyAsync(IReadOnlyList<JobDto> interrupted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(interrupted);
        foreach (var job in interrupted.Where(j => j.Tool is ToolIds.CephPoolDestroy or ToolIds.CephFsDestroy))
        {
            try
            {
                if (CephSetupRules.RunningCephJob(jobs.GetRecent(), job.DatacenterId) is { } running)
                {
                    logger.LogWarning("Destruction Ceph interrompue ({Job}) : rien remis en état, « {Running} » tourne sur le datacenter", job.Id, running.Title);
                    continue;
                }

                var (datacenter, overview) = await OverviewAsync(job.DatacenterId, ct);
                var node = overview.Node!;
                var user = new AppUser(job.RequestedById ?? AppUser.System.Id, job.RequestedBy, [], null, job.CorrelationId);
                await StartLeftMdsAsync(datacenter, node, job, user, ct);
                if (!CephManageRules.LeftAllowed(job))
                    continue;
                var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephPoolDelete, user, static _ => Task.CompletedTask, ct, "0",
                    auditDetails: F(Messages.CephDestroy_Flag, $"non ({job.Title})"));
                if (!run.Success)
                    logger.LogWarning("Destruction Ceph interrompue ({Job}) : destruction restée autorisée sur {Datacenter} ({Message})", job.Id, datacenter.Name, run.Error ?? run.Tail);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Destruction Ceph interrompue ({Job}) : non remise en état", job.Id);
            }
        }
    }

    public async Task<bool> DestroyLeftAllowedAsync(string datacenterId, CancellationToken ct)
    {
        const string Key = "mon_allow_pool_delete";
        if (CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenterId) is not null)
            return false;
        var overview = await ceph.GetOverviewAsync(datacenterId, false, ct);
        if (!overview.Available || overview.Node is not { } node)
            return false;
        var values = await clients.CreateReader(await inventory.GetDatacenterAsync(datacenterId, ct)).GetAsync<JsonElement>($"nodes/{node}/ceph/cfg/value",
            new Dictionary<string, string?> { ["config-keys"] = $"mon:{Key}" }, ct);
        return values.ValueKind == JsonValueKind.Object && values.TryGetProperty("mon", out var keys) && keys.ValueKind == JsonValueKind.Object
               && keys.TryGetProperty(Key, out var value) && value.ToString() is { } text
               && (text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase));
    }

    public async Task ForbidDestroyAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var (datacenter, overview) = await OverviewAsync(datacenterId, ct);
        EnsureIdle(datacenter.Id);
        await HealthFixScript.RunAsync(ssh, datacenter, overview.Node!, NodeSshCommand.CephPoolDelete, user, ct, "0", F(Messages.CephDestroy_Flag, "non"));
    }

    /// <summary>Metadata servers stopped by an interrupted destruction whose CephFS is still there: started again, each one on its own.</summary>
    private async Task StartLeftMdsAsync(DatacenterRecord datacenter, string node, JobDto job, AppUser user, CancellationToken ct)
    {
        if (job.Tool != ToolIds.CephFsDestroy)
            return;
        var hosts = await MdsHostsAsync(datacenter, node, ct);
        if (CephManageRules.LeftStopped(job, hosts.Keys) is not { Count: > 0 } left
            || !(await FileSystemsAsync(datacenter, node, ct)).Any(f => CephManageRules.Destroys(job, f.Name)))
            return;
        foreach (var mds in left)
        {
            try
            {
                await MdsAsync(datacenter, user, AuditActions.CephFsDestroy, hosts[mds], mds, true, ct);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Destruction Ceph interrompue ({Job}) : serveur de métadonnées {Mds} non relancé ({Message})", job.Id, mds, ex.Message);
            }
        }
    }

    private Task<string?> MdsAsync(DatacenterRecord datacenter, AppUser user, string action, string host, string mds, bool start, CancellationToken ct) =>
        WriteAsync(datacenter, user, action, host, F(start ? Messages.CephDestroy_MdsBackStep : Messages.CephDestroy_MdsStep, mds),
            w => w.PostAsync($"nodes/{host}/ceph/{(start ? "start" : "stop")}", [new("service", $"mds.{mds}")], ct));

    private async Task<IReadOnlyList<CephFileSystemPools>> FileSystemsAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        CephCreateParsers.FileSystems(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/ceph/fs", ct: ct));

    /// <summary>Is the CephFS still there? Unreadable: yes (starting a server that already runs does nothing).</summary>
    private async Task<bool> FsExistsAsync(DatacenterRecord datacenter, string node, string name, CancellationToken ct)
    {
        try
        {
            return (await FileSystemsAsync(datacenter, node, ct)).Any(f => f.Name == name);
        }
        catch (ApiException)
        {
            return true;
        }
    }

    /// <summary>
    ///     The plan of this datacenter, refused as well when a storage of another datacenter is on this Ceph (external storage, "monhost"), or when
    ///     the storages of another datacenter cannot be read. <paramref name="read" />: datacenters whose name may be told to the caller.
    /// </summary>
    private async Task<CephDestroyPlanDto> PlanAsync(DatacenterRecord datacenter, CephOverviewDto overview, string name, bool fileSystem, AccessScope read,
        CancellationToken ct)
    {
        var plan = await OwnPlanAsync(datacenter, overview, name, fileSystem, ct);
        if (plan.Refusal is not null)
            return plan;
        var monitors = overview.Monitors.Select(m => m.Address).ToList();
        var others = await Task.WhenAll((await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id).Select(async other =>
        {
            var told = read.CoversDatacenter(other.Id) ? other.Name : Messages.CephDestroy_HiddenDatacenter;
            try
            {
                var config = await clients.CreateReader(other).GetAsync<JsonElement>("storage", ct: ct);
                var users = config.ValueKind == JsonValueKind.Array
                    ? config.EnumerateArray().Select(PveJson.TextMap).Where(s => CephManageRules.UsesFromOutside(s, name, fileSystem, monitors))
                        .Select(s => read.CoversDatacenter(other.Id) ? $"{told} : {s.GetValueOrDefault("storage")}" : told).Distinct(StringComparer.Ordinal).ToList()
                    : [];
                return (Users: users, Unread: (string?)null);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Destruction Ceph de {Name} : stockages de {Datacenter} illisibles ({Message})", name, other.Name, ex.Message);
                return (Users: [], Unread: told);
            }
        }));
        return plan with { Refusal = CephManageRules.OutsideRefusal(name, [.. others.SelectMany(o => o.Users)], [.. others.Select(o => o.Unread).OfType<string>().Distinct(StringComparer.Ordinal)]) };
    }

    /// <summary>Pools, storages that use them (GET /storage), VMs that have a disk on these storages, metadata servers, refusals.</summary>
    private async Task<CephDestroyPlanDto> OwnPlanAsync(DatacenterRecord datacenter, CephOverviewDto overview, string name, bool fileSystem, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var node = overview.Node!;
        var fsList = await FileSystemsAsync(datacenter, node, ct);
        var config = await reader.GetAsync<JsonElement>("storage", ct: ct);
        var declared = config.ValueKind == JsonValueKind.Array ? config.EnumerateArray().Select(PveJson.TextMap).ToList() : [];
        if (fileSystem)
        {
            if (fsList.FirstOrDefault(f => f.Name == name) is not { } fs)
                return new CephDestroyPlanDto { Name = name, FileSystem = true, Refusal = F(Messages.CephDestroy_Unknown, name) };
            // A CephFS storage without "fs-name" refers to the default CephFS: counted if there is only one.
            var users = declared.Where(s => s.GetValueOrDefault("type") == "cephfs"
                                            && (s.GetValueOrDefault("fs-name") ?? (fsList.Count == 1 ? name : null)) == name)
                .Select(s => s.GetValueOrDefault("storage") ?? "").ToList();
            var mds = CephCreateParsers.Mds(await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/mds", ct: ct)).Select(m => m.Name).ToList();
            return new CephDestroyPlanDto
            {
                Name = name, FileSystem = true, Pools = fs.Pools, Storages = users, Mds = mds,
                BytesUsed = overview.Pools.Where(p => fs.Pools.Contains(p.Name)).Sum(CephPoolRules.NetUsed),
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
        var fsPools = fsList.SelectMany(f => f.Pools).ToHashSet(StringComparer.Ordinal);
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
