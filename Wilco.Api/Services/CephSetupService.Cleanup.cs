using System.Collections.Concurrent;
using System.Text.Json;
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

/// <summary>
///     "Make room" (Ceph): read-only diagnosis (Ceph view read again, "ceph-space" through the SSH key on each monitor
///     node, images of the RBD storages, old snapshots of VMs with a Ceph disk) and job of one step per checked action (RBD trash,
///     upmap rebalancing, monitor database compacted, old logs), then Ceph read again. Armed, audited (no. 32·93). Rules:
///     <see cref="CephCleanupRules" />.
/// </summary>
internal sealed partial class CephSetupService
{
    /// <summary>What the window shows, and what is needed to launch: the node that reads the cluster (trash, balancer).</summary>
    private sealed record CleanupPlan(DatacenterRecord Datacenter, CephOverviewDto Overview, CephCleanupDto View, string? EntryNode);

    public async Task<CephCleanupDto> CleanupAsync(string datacenterId, string? node, CancellationToken ct) =>
        (await CleanupPlanAsync(datacenterId, node, ct)).View;

    public async Task<JobDto> StartCleanupAsync(string datacenterId, CephCleanupRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = await CleanupPlanAsync(datacenterId, null, ct);
        var datacenter = plan.Datacenter;
        var title = F(Messages.CephClean_Title, datacenter.Name);
        // Validated again against the actions read again: an action no longer proposed as is (trash emptied, balancer already in upmap) is refused.
        if (CephCleanupRules.Refusal(request.Gestures, plan.View.Gestures, out var changed) is { } refusal)
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCleanup, title,
                changed ? ApiException.Conflict(refusal) : ApiException.InvalidState(refusal));
        var chosen = plan.View.Gestures.Where(g => request.Gestures.Contains(g.Id, StringComparer.Ordinal)).ToList();
        try
        {
            EnsureIdle(datacenter.Id);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.CephCleanup, null), ct);
            foreach (var command in chosen.Select(g => Command(g.Kind)).Distinct())
                await clients.EnsureNodeCommandArmedAsync(datacenter, user, command, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCleanup, title, ex);
        }

        var steps = chosen.Select(g => CleanupStep(plan, g, user)).ToList();
        steps.Add(new JobStep(Messages.CephClean_Step_Reread, async (context, token) =>
        {
            var after = await ceph.GetOverviewAsync(datacenter.Id, true, token);
            var left = after.Available ? CephCleanupRules.Signals(after) : [];
            await context.ReportAsync(!after.Available ? F(Messages.CephClean_Reread_Unread, after.Error)
                : left.Count == 0 ? Messages.CephClean_Reread_Clear
                : F(Messages.CephClean_Reread_Left, string.Join(Words.Semicolon, left.Select(s => s.Text))));
            return null;
        }) { Always = true });
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephCleanup, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    private static NodeSshCommand Command(CephCleanupKind kind) => kind switch
    {
        CephCleanupKind.TrashPurge => NodeSshCommand.CephTrashPurge,
        CephCleanupKind.Balancer => NodeSshCommand.CephBalancerUpmap,
        CephCleanupKind.MonCompact => NodeSshCommand.CephMonCompact,
        _ => NodeSshCommand.SysClean
    };

    /// <summary>One step per action: the SSH key command on the right node, its result reported in the job.</summary>
    private JobStep CleanupStep(CleanupPlan plan, CephCleanupGestureDto gesture, AppUser user)
    {
        var datacenter = plan.Datacenter;
        var (node, argument) = gesture.Kind switch
        {
            CephCleanupKind.TrashPurge => (plan.EntryNode, gesture.Target),
            CephCleanupKind.Balancer => (plan.EntryNode, null),
            CephCleanupKind.MonCompact => (plan.View.Monitors.First(m => m.Name == gesture.Target).Node, NodeSshRules.CephDaemonArgument(gesture.Target)),
            _ => (gesture.Target, SystemDiskUsage.Argument(settings))
        };
        var command = Command(gesture.Kind);
        return new JobStep(gesture.Label, async (context, token) =>
        {
            if (node is null)
                throw ApiException.InvalidState(Messages.CephClean_NoNode);
            // A trash is emptied for good: what was shown must still be what it holds.
            if (gesture.Kind == CephCleanupKind.TrashPurge
                && !CephCleanupRules.TrashAsShown(plan.View.Pools, (await CleanupPlanAsync(datacenter.Id, null, token)).View.Pools, gesture.Target))
                throw await RefuseCreateAsync(datacenter, user, AuditActions.CephCleanup, gesture.Label, ApiException.InvalidState(Messages.CephClean_Changed));
            var run = await ssh.RunAsync(datacenter, node, command, user, lines => context.AppendOutputAsync(lines), token, argument,
                auditDetails: gesture.Label, auditAction: AuditActions.CephCleanup);
            if (!run.Success)
                throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_Failed, NodeSshRules.Wire(command, argument), node, LastLine(run) ?? run.Error));
            await context.ReportAsync(Done(gesture, run.Output));
            return null;
        });
    }

    /// <summary>What the action did, read from the script output.</summary>
    private static string Done(CephCleanupGestureDto gesture, string output)
    {
        string Kb(string key) => NodeSshRules.OutputNumber(output, key) is { } kb ? InventoryFigures.Size(kb * 1024) : "?";
        return gesture.Kind switch
        {
            CephCleanupKind.TrashPurge => F(Messages.CephClean_Done_Trash, gesture.Target, NodeSshRules.OutputNumber(output, "trash-before") ?? 0,
                NodeSshRules.OutputNumber(output, "trash-after") ?? 0),
            CephCleanupKind.Balancer => Messages.CephClean_Done_Balancer,
            CephCleanupKind.MonCompact => F(Messages.CephClean_Done_Compact, gesture.Target, Kb("mon-store-before"), Kb("mon-store-after")),
            _ => F(Messages.CephClean_Done_Logs, gesture.Target, Kb("freed"))
        };
    }

    /// <summary>
    ///     Diagnosis: Ceph read again (unreadable: refused, its reason), "ceph-space" on each monitor node (a silent node is reported, the
    ///     others remain), images of the RBD storages per pool, old snapshots of the VMs that have a disk there, proposed actions.
    /// </summary>
    private async Task<CleanupPlan> CleanupPlanAsync(string datacenterId, string? focus, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephClean_NoCeph);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var unread = new List<string>();

        // SSH key: each monitor node reads its database, its disk and its log; the first that answers gives the trash and the balancer.
        var monitors = new List<CephCleanupMonDto>();
        CephCleanupRules.SpaceRead? cluster = null;
        string? entry = null;
        foreach (var mon in overview.Monitors.OrderBy(m => m.Name == focus ? 0 : 1).ThenBy(m => m.Name, StringComparer.Ordinal))
        {
            var node = nodes.Contains(mon.Name) ? mon.Name : null;
            if (node is null)
            {
                monitors.Add(new CephCleanupMonDto { Name = mon.Name, Error = F(Messages.Sante_Fix_MonDisk_Unknown, mon.Name) });
                continue;
            }

            NodeSshRun run;
            try
            {
                run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephSpace, AppUser.System, static _ => Task.CompletedTask, ct);
            }
            catch (ApiException ex)
            {
                run = new NodeSshRun(false, ex.Message, null);
            }

            if (!run.Success)
            {
                monitors.Add(new CephCleanupMonDto
                {
                    Name = mon.Name, Node = node, Error = CephCleanupRules.MonitorError(node, run.Error), ScriptOld = run.Reason == NodeSshVerifyReason.ScriptOld
                });
                continue;
            }

            var read = CephCleanupRules.ParseSpace(run.Output);
            (cluster, entry) = cluster is null ? (read, node) : (cluster, entry);
            var store = read.Stores.FirstOrDefault(s => s.Monitor == mon.Name);
            monitors.Add(new CephCleanupMonDto
            {
                Name = mon.Name, Node = node, StoreBytes = store.Monitor is null ? null : store.Kb * 1024, DiskUsedPercent = read.MonDiskPercent,
                JournalBytes = read.JournalKb * 1024
            });
        }

        if (cluster is null)
            unread.Add(Messages.CephClean_Unread_Ssh);
        var (images, snapshots) = await RbdUsageAsync(datacenter, overview.Node, unread, ct);
        var capacity = overview.Capacity ?? new CephCapacityDto();
        var pools = overview.Pools.Where(p => !p.System).OrderByDescending(p => p.BytesUsed).Select(p => new CephCleanupPoolDto
        {
            Name = p.Name, BytesUsed = p.BytesUsed, PercentUsed = p.PercentUsed, QuotaBytes = p.QuotaBytes,
            ImageCount = images.TryGetValue(p.Name, out var i) ? i.Count : null, ImageBytes = images.TryGetValue(p.Name, out var b) ? b.Bytes : 0,
            TrashImages = cluster?.Trash.TryGetValue(p.Name, out var t) == true ? t : null,
            OldSnapshots = images.TryGetValue(p.Name, out var v) ? snapshots.Count(s => v.VmIds.Contains(s.VmId)) : 0,
            Nearfull = CephCleanupRules.PoolRatio(p) >= capacity.NearfullRatio, Full = CephCleanupRules.PoolRatio(p) >= capacity.FullRatio
        }).ToList();
        var level = CephHealthLevel.Of(overview);
        var running = Running(datacenter.Id);
        var focused = CephCleanupRules.Focus(monitors, focus);
        var view = new CephCleanupDto
        {
            Datacenter = datacenter.ToRef(), Health = overview.Health, Level = level, Signals = CephCleanupRules.Signals(overview),
            Pools = pools, Monitors = focused, Snapshots = snapshots, SnapshotDays = (int)settings.GetInteger(HealthSettings.SnapshotMaxDays),
            BalancerMode = cluster?.BalancerMode, BalancerActive = cluster?.BalancerActive, Unread = unread, RunningJobId = running?.Id,
            RunningJobTitle = running?.Title,
            Gestures = CephCleanupRules.Gestures(pools, cluster?.BalancerMode, cluster?.BalancerActive, focused, level, running?.Title)
        };
        return new CleanupPlan(datacenter, overview, view, entry);
    }

    /// <summary>
    ///     Images of the Proxmox RBD storages, per pool (pool of the storage, "rbd" by default), and old snapshots (Health setting)
    ///     of the VMs and containers that have a disk there. An impossible reading is reported in <paramref name="unread" />, never an error.
    /// </summary>
    private async Task<(Dictionary<string, (int Count, long Bytes, HashSet<int> VmIds)> Images, IReadOnlyList<CephCleanupSnapshotDto> Snapshots)> RbdUsageAsync(
        DatacenterRecord datacenter, string? entry, List<string> unread, CancellationToken ct)
    {
        var images = new Dictionary<string, (int Count, long Bytes, HashSet<int> VmIds)>(StringComparer.Ordinal);
        var reader = clients.CreateReader(datacenter);
        var readPools = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var storages = await reader.GetAsync<JsonElement>("storage", ct: ct);
            foreach (var storage in storages.ValueKind == JsonValueKind.Array ? storages.EnumerateArray() : Enumerable.Empty<JsonElement>())
            {
                if (Text(storage, "type") != "rbd" || Text(storage, "storage") is not { } id || entry is null || Text(storage, "monhost") is not null)
                    continue;
                var pool = Text(storage, "pool") ?? "rbd";
                // Two storages on the same pool (same namespace) list the same volumes: the pool is read only once.
                if (!readPools.Add(pool + "/" + Text(storage, "namespace")))
                    continue;
                var content = await reader.GetAsync<List<PveStorageContent>>($"nodes/{Uri.EscapeDataString(entry)}/storage/{Uri.EscapeDataString(id)}/content",
                    new Dictionary<string, string?> { ["content"] = "images" }, ct);
                var row = images.TryGetValue(pool, out var r) ? r : (0, 0L, new HashSet<int>());
                foreach (var image in content)
                {
                    row = (row.Item1 + 1, row.Item2 + (image.Size ?? 0), row.Item3);
                    if (image.VmId is { } vmid)
                        row.Item3.Add(vmid);
                }

                images[pool] = row;
            }
        }
        catch (ApiException ex)
        {
            unread.Add(F(Messages.CephClean_Unread_Storage, ex.Message));
        }

        var vmids = images.Values.SelectMany(i => i.VmIds).ToHashSet();
        if (vmids.Count == 0)
            return (images, []);
        var days = (int)settings.GetInteger(HealthSettings.SnapshotMaxDays);
        var now = time.GetUtcNow();
        var found = new ConcurrentBag<CephCleanupSnapshotDto>();
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate && vmids.Contains(g.VmId)).ToList();
        var failed = 0;
        await Parallel.ForEachAsync(guests, new ParallelOptions { MaxDegreeOfParallelism = (int)settings.GetInteger(HealthSettings.SnapshotReads), CancellationToken = ct },
            async (guest, token) =>
            {
                try
                {
                    var list = await reader.GetAsync<List<PveSnapshot>>(
                        $"nodes/{Uri.EscapeDataString(guest.Node)}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId}/snapshot", ct: token);
                    foreach (var snap in list.Where(s => s.Name != "current" && s.SnapTime is not null))
                        if (SnapshotAgeRules.Oldest([(snap.Name, snap.SnapTime)], now, days) is { } old)
                            found.Add(new CephCleanupSnapshotDto
                            {
                                VmId = guest.VmId, Guest = guest.Name, Snapshot = old.Name, Days = old.Days, Link = AppLinks.Guest(datacenter.Id, guest.VmId, "snapshots")
                            });
                }
                catch (ApiException)
                {
                    Interlocked.Increment(ref failed);
                }
            });
        if (failed > 0)
            unread.Add(F(Messages.CephClean_Unread_Snapshots, failed));
        return (images, [.. found.OrderByDescending(s => s.Days).ThenBy(s => s.VmId)]);
    }

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
