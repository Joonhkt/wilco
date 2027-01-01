using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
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
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

public interface INodeRemovalService
{
    /// <summary>Nodes of the datacenter and, with a node chosen, its removal plan (nothing is modified).</summary>
    Task<NodeRemovalPageDto> PageAsync(string datacenterId, string? node, AppUser user, CancellationToken ct);

    /// <summary>Name typed again, plan read again, then a job that does everything, stopped at the first error, under arming, audited.</summary>
    Task<JobDto> RemoveAsync(string datacenterId, string node, NodeRemovalRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Remove a node from the cluster (Tools › Danger zone), the script does everything: take the node out of HA, move its VMs (online node:
///     migrations; dead node: configuration of the VMs on shared storage moved, those on local disk lost), empty Ceph (OSDs marked out,
///     rebalancing awaited, stopped, purged; monitor, manager, MDS removed), clean storage.cfg and the replications, shut down the node,
///     pvecm delnode, erase its traces. A job in subtasks computed when they start (<see cref="NodeRemovalRules" />), stopped at the first
///     error. Writes through the Proxmox API (armed client, audited); the maintenance SSH key only for delnode, the VM configuration
///     of a dead node, the OSD purge and the /etc/pve cleanups (<see cref="NodeSshService" />, arming veto, audit).
/// </summary>
internal sealed class NodeRemovalService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IJobRunner jobs,
    MaintenanceRegistry maintenances,
    IAuditService audit,
    IToolsService tools,
    GuestMoveSteps moves,
    JobWaiter waiter,
    ITaskTracker tracker,
    ISettingsService settings,
    NodeDownClock downClock,
    NodeOffProbe offProbe,
    TimeProvider time,
    ILogger<NodeRemovalService> logger) : INodeRemovalService
{
    /// <summary>One launch at a time: two clicks never launch two removals.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    public async Task<NodeRemovalPageDto> PageAsync(string datacenterId, string? node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var cluster = await ReadClusterAsync(datacenter, ct);
        var now = time.GetUtcNow();
        var cards = cluster.Nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new NodeRemovalNodeDto
        {
            // Templates included, like "Move the VMs" (they leave the node too).
            Name = n.Name, Online = n.Online, Guests = cluster.Guests.Count(g => g.Node == n.Name && !g.IsTemplate), Templates = cluster.Guests.Count(g => g.Node == n.Name && g.IsTemplate),
            Osds = cluster.Ceph.OsdsByHost.GetValueOrDefault(n.Name)?.Count ?? 0, Monitor = cluster.Ceph.Monitors.Contains(n.Name),
            OfflineNote = !n.Online && downClock.Since(datacenter.Id, n.Name) is { } since
                ? F(Messages.NodeRemoval_OfflineSince, DisplayFormat.Uptime((long)Math.Max(60, (now - since).TotalSeconds)))
                : null
        }).ToList();
        if (string.IsNullOrEmpty(node))
            return new NodeRemovalPageDto { Nodes = cards };
        var (facts, running) = await FactsAsync(datacenter, cluster, node, user, null, ct);
        return new NodeRemovalPageDto { Nodes = cards, Plan = PlanOf(facts, running) };
    }

    public async Task<JobDto> RemoveAsync(string datacenterId, string node, NodeRemovalRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Irreversible action: the node name typed again, checked again here (a direct call does not get past it).
        if (!NodeRemovalRules.IsConfirmed(request.Confirm, node))
            throw await RefuseAsync(datacenter, user, node, ApiException.Validation(F(Messages.NodeRemoval_Confirm, node)));

        await _Launch.WaitAsync(ct);
        try
        {
            using var reserved = await ReserveAsync(datacenter, user, node);
            var cluster = await ReadClusterAsync(datacenter, ct);
            var (facts, running) = await FactsAsync(datacenter, cluster, node, user, null, ct);
            if (running is not null)
                throw await RefuseAsync(datacenter, user, node, ApiException.Conflict(F(Messages.NodeRemoval_Busy, running.Title), JobRules.PagePath(running.Id)));
            var plan = PlanOf(facts, null);
            if (plan.Refusals.Count > 0)
                throw await RefuseAsync(datacenter, user, node, ApiException.InvalidState(NodeRemovalRules.Refused(node, plan.Refusals)));
            if (facts.Off is { } off && NodeRemovalRules.OffRefusal(node, off, request.PoweredOff) is { } unproven)
                throw await RefuseAsync(datacenter, user, node, ApiException.InvalidState(NodeRemovalRules.Refused(node, [unproven])));

            var run = new RemovalRun(datacenter, user, node, facts.Online, facts.Guests.Where(g => g.Lost).Select(g => g.VmId).ToHashSet(), request.PoweredOff);
            var job = await jobs.StartPhasesAsync(ToolIds.NodeRemove, F(Messages.NodeRemoval_Title, node), datacenter, user, Phases(run, plan),
                AppLinks.RemoveNode(datacenter.Id));
            maintenances.RegisterRemoval(datacenter.Id, node, job.Id);
            return job;
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>One launch at a time on the cluster, whatever the operation; refused: audited like the other refusals.</summary>
    private async Task<IDisposable> ReserveAsync(DatacenterRecord datacenter, AppUser user, string node)
    {
        try
        {
            return maintenances.Reserve(datacenter);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(datacenter, user, node, ex);
        }
    }

    /// <summary>
    ///     Removal refused before launch (name mistyped, operation in progress, plan refused): audited with the reason, then the error.
    /// </summary>
    private async Task<ApiException> RefuseAsync(DatacenterRecord datacenter, AppUser user, string node, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.NodeRemove, AuditEntityTypes.Node, node,
            new AuditContext { EntityName = node, Datacenter = datacenter, Success = false, Details = refusal.Message });
        return refusal;
    }

    private static NodeRemovalPlanDto PlanOf(NodeRemovalFacts facts, JobDto? running) =>
        NodeRemovalRules.Plan(facts) with { RunningJobId = running?.Id, RunningJobTitle = running?.Title };

    // ------------------------------------------------------------------ lecture

    /// <summary>Nodes, VMs and Ceph of the datacenter, read again (inventory invalidated first).</summary>
    private async Task<ClusterRead> ReadClusterAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        var ceph = await ReadCephAsync(clients.CreateReader(datacenter), nodes, ct);
        return new ClusterRead(nodes, guests, ceph);
    }

    /// <summary>Everything the plan needs for this node; the running job that prevents acting (other than <paramref name="ignoreJob" />).</summary>
    private async Task<(NodeRemovalFacts Facts, JobDto? Running)> FactsAsync(DatacenterRecord datacenter, ClusterRead cluster, string node, AppUser user,
        string? ignoreJob, CancellationToken ct)
    {
        if (ProxmoxValidator.NodeName(node) is not null)
            throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        var target = cluster.Nodes.FirstOrDefault(n => string.Equals(n.Name, node, StringComparison.Ordinal))
                     ?? throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));

        var reader = clients.CreateReader(datacenter);
        var haTask = ReadHaAsync(reader, ct);
        var resourcesTask = OptionalAsync(() => reader.GetAsync<List<PveHaResourceEntry>>("cluster/ha/resources", ct: ct));
        // Another node that its management card is stopping: no longer one of those that will remain.
        var remaining = maintenances.ForQuorum(datacenter.Id, cluster.Nodes, node);
        var quorumTask = ClusterFacts.ReadQuorumVotesAsync(reader, remaining, ct);
        var quorateTask = ReadQuorateAsync(reader, ct);
        var storagesTask = OptionalAsync(() => reader.GetAsync<List<PveStorageConfig>>("storage", ct: ct));
        var replicationTask = OptionalAsync(() => reader.GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct));
        var backupsTask = OptionalAsync(() => reader.GetAsync<List<PveBackupJob>>("cluster/backup", ct: ct));
        var offTask = target.Online ? null : offProbe.ReadAsync(datacenter, cluster.Nodes, node, card: true, ct);
        var networkTask = target.Online ? PendingNetwork.RefusalAsync(reader, node, ct) : Task.FromResult<string?>(null);
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = hasKey ? await ssh.JoinedAsync(datacenter.Id, ct) : new Dictionary<string, int?>(StringComparer.Ordinal);
        var (runner, problem) = NodeRemovalRules.ChooseRunner(node, cluster.Nodes.Select(n => (n.Name, n.Online)).ToList(), hasKey, joined);

        var replications = await replicationTask;
        var (guests, guestsError) = target.Online
            ? (await OnlineGuestsAsync(datacenter, cluster, node, ct), null)
            : await DeadGuestsAsync(datacenter, cluster, node, runner, user, replications, ct);
        var ha = await haTask;
        var (quorum, votes) = await quorumTask;
        var storages = await storagesTask;

        var facts = new NodeRemovalFacts
        {
            DatacenterId = datacenter.Id, Node = node, Online = target.Online, Guests = guests, GuestsError = guestsError,
            Ha = ha.Entries?.Where(e => NodeRemovalRules.Cites(e.Nodes, node)).ToList(), HaError = ha.Error,
            HaResources = (await resourcesTask)?.Select(r => new NodeRemovalHaResource(r.Sid, r.Group)).ToList() ?? [],
            Passkey = datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey),
            Ceph = CephFacts(cluster.Ceph, node),
            Storages = storages?.Where(s => !string.IsNullOrWhiteSpace(s.Nodes)).Select(s => new NodeRemovalStorage(s.Storage, s.Nodes)).ToList(),
            Replications = replications?.Select(r => new NodeRemovalReplication(r.Id, r.Source, r.Target)).ToList(),
            PinnedBackups = (await backupsTask)?.Where(b => string.Equals(b.Node, node, StringComparison.Ordinal)).Select(b => b.Id).Order(StringComparer.Ordinal).ToList(),
            ClusterNodes = cluster.Nodes.Count, OnlineOthers = remaining.Count(n => n.Online && n.Name != node), Votes = VotesOf(votes, node), Quorate = await quorateTask,
            QDevice = quorum.QDevice, Runner = runner, RunnerProblem = problem, Off = offTask is null ? null : await offTask, PendingNetwork = await networkTask
        };
        var running = NodeRemovalRules.RunningConflict(jobs.GetRecent().Where(j => j.Id != ignoreJob), datacenter.Id);
        return (facts, running);
    }

    /// <summary>
    ///     Online node: its VMs and containers, and the host node that the evacuation gives them (placement by RAM, HA groups, maintenance);
    ///     a template, to the online node with the most free memory.
    /// </summary>
    private async Task<IReadOnlyList<NodeRemovalGuest>> OnlineGuestsAsync(DatacenterRecord datacenter, ClusterRead cluster, string node, CancellationToken ct)
    {
        var onNode = cluster.Guests.Where(g => g.Node == node).OrderBy(g => g.VmId).ToList();
        if (onNode.Count == 0)
            return [];
        var preview = await tools.PreviewAsync(datacenter.Id, ToolIds.Evacuate, node, true, false, ct);
        var items = preview.Items.ToDictionary(i => i.VmId);
        var templates = NodeRemovalRules.RecoverTargets(onNode.Where(g => g.IsTemplate).Select(g => (g.VmId, g.MemTotal)), FreeMemory(cluster.Nodes, node));
        return onNode.Select(g =>
        {
            var guest = new NodeRemovalGuest { VmId = g.VmId, Name = g.Name, Type = g.Type, Running = g.IsRunning, Template = g.IsTemplate, HaManaged = g.HaState is not null };
            if (g.IsTemplate)
                return guest with { Target = templates.GetValueOrDefault(g.VmId) };
            return items.TryGetValue(g.VmId, out var item)
                ? guest with { Target = item.Applicable ? item.Argument : null, Problem = item.Applicable ? null : item.Reason }
                : guest;
        }).ToList();
    }

    /// <summary>
    ///     Dead node: configuration of its VMs read through the SSH key from another node (the Proxmox API goes through the node itself), disks
    ///     compared to the shared storages; VMs on shared storage taken over by the online node with the most free memory; those whose local
    ///     disks have a copy elsewhere left to the person; the others lost. Without a node for reading, the VMs of the inventory, without classification (the refusal says why).
    /// </summary>
    private async Task<(IReadOnlyList<NodeRemovalGuest> Guests, string? Error)> DeadGuestsAsync(DatacenterRecord datacenter, ClusterRead cluster, string node,
        string? runner, AppUser user, IReadOnlyList<PveReplicationJob>? replications, CancellationToken ct)
    {
        var known = cluster.Guests.Where(g => g.Node == node).ToDictionary(g => g.VmId);
        var online = cluster.Nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        if (runner is null)
        {
            return (known.Values.OrderBy(g => g.VmId).Select(g => new NodeRemovalGuest
            {
                VmId = g.VmId, Name = g.Name, Type = g.Type, Template = g.IsTemplate, HaManaged = g.HaState is not null
            }).ToList(), null);
        }

        var (confs, error) = await GuestConfsAsync(datacenter, runner, node, user, ct);
        if (error is not null)
            return ([], error);
        var storages = (await inventory.GetStoragesAsync(datacenter, ct)).GroupBy(s => s.Storage, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var reader = clients.CreateReader(datacenter);
        var guests = new List<NodeRemovalGuest>();
        foreach (var c in confs)
        {
            known.TryGetValue(c.VmId, out var summary);
            var local = GuestLocalityRules.Analyze(c.Type, c.Config, storages, new HashSet<string>(StringComparer.Ordinal)).LocalStorages;
            if (local.Count > 0 && replications is null)
                return ([], Messages.NodeRemoval_Config_ReplicationsUnreadable);
            // The list of replications, disabled ones included, does not say whether they have run (their state lives on the dead node): the volumes on
            // the target do (the 1st synchronization creates them). A target that is off too has nothing read: its copy is doubtful, never absent.
            var copies = new List<(string Node, IReadOnlyDictionary<string, IReadOnlyList<string>> Present)>();
            if (local.Count > 0)
            {
                foreach (var to in replications!.Where(r => r.Guest == c.VmId || r.Id.StartsWith($"{c.VmId}-", StringComparison.Ordinal))
                             .Select(r => r.Target).OfType<string>().Where(t => t != node).Distinct(StringComparer.Ordinal))
                    copies.Add((to, online.Contains(to) ? await VolumesOnAsync(reader, to, local, c.Type, c.VmId, ct) : ImmutableDictionary<string, IReadOnlyList<string>>.Empty));
            }

            var name = summary?.Name ?? c.Config.GetValueOrDefault(c.Type == GuestType.Lxc ? "hostname" : "name") ?? "";
            guests.Add(new NodeRemovalGuest
            {
                VmId = c.VmId, Name = name, Type = c.Type, Template = c.Config.GetValueOrDefault("template") == "1", HaManaged = summary?.HaState is not null,
                LocalStorages = local, Copies = ProxmoxMoveRules.Copies(c.Type, c.VmId, node, LocalVolumes(c.Config, local), copies)
            });
        }

        guests = [.. guests.OrderBy(g => g.VmId)];
        var memory = confs.ToDictionary(c => c.VmId, c => long.TryParse(c.Config.GetValueOrDefault("memory"), CultureInfo.InvariantCulture, out var mb) ? mb << 20 : 512L << 20);
        var free = FreeMemory(cluster.Nodes, node).ToDictionary(n => n.Name, n => n.Free, StringComparer.Ordinal);
        var targets = NodeRemovalRules.RecoverTargets(guests.Where(g => g.LocalStorages.Count == 0).Select(g => (g.VmId, memory[g.VmId])), free.Select(f => (f.Key, f.Value)));
        return (guests.Select(g => g.LocalStorages.Count > 0 ? g : g with { Target = targets.GetValueOrDefault(g.VmId) }).ToList(), null);
    }

    /// <summary>Disks of the configuration ("storage:volume") on local storages, without ISO drive, cloud-init or detached disk.</summary>
    internal static IReadOnlyList<string> LocalVolumes(IReadOnlyDictionary<string, string> config, IReadOnlyCollection<string> localStorages) =>
    [
        .. config.Where(kv => ProxmoxValidator.DiskKey(kv.Key) is null)
            .Select(kv => GuestConfigParser.ParseDisk(kv.Key, kv.Value))
            .Where(d => d is { IsUnused: false, IsCloudInit: false, IsCdrom: false, Storage: { } s } && localStorages.Contains(s, StringComparer.Ordinal))
            .Select(d => $"{d!.Storage}:{d.Volume}").Distinct(StringComparer.Ordinal)
    ];

    /// <summary>Volumes of the VM ("images" content) or of the container ("rootdir") on each storage of the node; an unreadable storage: absent (no proven copy).</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> VolumesOnAsync(ProxmoxClient reader, string node, IReadOnlyList<string> storages,
        GuestType type, int vmId, CancellationToken ct)
    {
        var owners = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var storage in storages)
        {
            try
            {
                var content = await reader.GetAsync<List<PveStorageContent>>($"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(storage)}/content",
                    new Dictionary<string, string?> { ["content"] = type == GuestType.Lxc ? "rootdir" : "images", ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture) }, ct);
                owners[storage] = [.. content.Where(v => v.VmId == vmId).Select(v => v.VolId)];
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Stockage {Storage} de {Node} illisible : copie répliquée de {VmId} non prouvée ({Message})", storage, node, vmId, ex.Message);
            }
        }

        return owners;
    }

    private static IEnumerable<(string Name, long Free)> FreeMemory(IEnumerable<NodeSummary> nodes, string node) =>
        nodes.Where(n => n.Online && n.Name != node).Select(n => (n.Name, Math.Max(0, n.MemTotal - n.MemUsed)));

    /// <summary>"guest-confs" of the script from <paramref name="runner" />: configuration of each VM of the offline node, or the reason.</summary>
    private async Task<(IReadOnlyList<(int VmId, GuestType Type, IReadOnlyDictionary<string, string> Config)> Confs, string? Error)> GuestConfsAsync(
        DatacenterRecord datacenter, string runner, string node, AppUser user, CancellationToken ct)
    {
        if (NodeSshRules.DelnodeArgument(node, runner) is not { } argument)
            return ([], F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        var run = await ssh.RunAsync(datacenter, runner, NodeSshCommand.GuestConfs, user, _ => Task.CompletedTask, ct, argument);
        return run.Success ? (NodeRemovalRules.ParseGuestConfs(run.Output), null) : ([], LastLine(run) ?? run.Error);
    }

    /// <summary>HA groups (PVE 8) and node affinity rules (PVE 9), each read if it exists; both unreadable: null and the reason.</summary>
    private static async Task<(IReadOnlyList<NodeRemovalHaEntry>? Entries, string? Error)> ReadHaAsync(ProxmoxClient reader, CancellationToken ct)
    {
        string? error = null;
        List<PveHaGroup>? groups = null;
        List<PveHaRule>? rules = null;
        try
        {
            groups = await reader.GetAsync<List<PveHaGroup>>("cluster/ha/groups", ct: ct);
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        try
        {
            rules = await reader.GetAsync<List<PveHaRule>>("cluster/ha/rules", ct: ct);
        }
        catch (ApiException ex)
        {
            error ??= ex.Message;
        }

        if (groups is null && rules is null)
            return (null, error);
        return ((groups ?? []).Select(g => new NodeRemovalHaEntry(g.Group, false, g.Nodes))
            .Concat((rules ?? []).Where(r => r.Type == "node-affinity").Select(r => new NodeRemovalHaEntry(r.Rule, true, r.Nodes)))
            .ToList(), null);
    }

    /// <summary>Ceph read from an online node: OSDs per node, monitors, managers, MDS, largest pool size.</summary>
    private static async Task<CephRead> ReadCephAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var snapshot = await CephReader.ReadAsync(reader, nodes, CephParts.OsdTree | CephParts.Pools | CephParts.Crush, ct);
        if (snapshot.Error is { } error)
            return new CephRead { Installed = true, Error = error };
        if (!snapshot.Installed)
            return new CephRead();
        if (snapshot.OsdTree is not { } tree)
            return new CephRead { Installed = true, Error = snapshot.Unread.Count > 0 ? snapshot.Unread[0] : Messages.Ceph_NoOnlineNode };
        var read = CephOsdTreeParser.Parse(tree, "");
        var parsed = read.Hosts.Where(h => h.Name.Length > 0).ToList();
        var hosts = parsed.ToDictionary(h => h.Name, h => (IReadOnlyList<int>)h.Osds.Select(o => o.Id).ToList(), StringComparer.Ordinal);
        var rules = snapshot.CrushMap is { } crushMap ? CephCrushMapParser.Rules(crushMap) : null;
        // Site rule: read in the CRUSH map; if the map is unreadable, those of the application (wilco_sites_…).
        var sitesRule = (snapshot.Pools ?? []).Where(p => p.Type != "erasure").Any(p =>
            rules?.FirstOrDefault(r => r.Name == p.CrushRuleName)?.Spread(read.Chains, p.Size)?.Spreads
            ?? p.CrushRuleName?.StartsWith(CephSiteRules.RulePrefix, StringComparison.Ordinal) == true);
        var managers = CephStatusParser.Managers(snapshot.Status);
        var mds = new HashSet<string>(StringComparer.Ordinal);
        var mdsUp = new List<(string? Host, string? Name, bool Active)>();
        try
        {
            foreach (var entry in (await reader.GetAsync<JsonElement>($"nodes/{snapshot.Node}/ceph/mds", ct: ct)).EnumerateArray())
            {
                var host = JsonRead.Text(JsonRead.Prop(entry, "host"));
                var name = JsonRead.Text(JsonRead.Prop(entry, "name"));
                if (host is not null)
                    mds.Add(host);
                if (name is not null)
                    mds.Add(name);
                if (JsonRead.Text(JsonRead.Prop(entry, "state")) is { } state && state.StartsWith("up:", StringComparison.Ordinal))
                    mdsUp.Add((host, name, state == "up:active"));
            }
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException)
        {
            // MDS list unreadable: none is removed, Ceph will report it if one remained.
        }

        var biggest = (snapshot.Pools ?? []).OrderByDescending(p => p.Size ?? 0).FirstOrDefault();
        return new CephRead
        {
            Installed = true, Node = snapshot.Node, OsdsByHost = hosts,
            Monitors = CephStatusParser.Monitors(snapshot.Status).Select(m => m.Name).ToHashSet(StringComparer.Ordinal),
            MonitorsInQuorum = CephStatusParser.Monitors(snapshot.Status).Where(m => m.InQuorum).Select(m => m.Name).ToHashSet(StringComparer.Ordinal),
            MdsUp = mdsUp,
            Managers = managers.Standbys.Append(managers.Active).OfType<string>().ToHashSet(StringComparer.Ordinal), Mds = mds,
            MaxPoolSize = biggest?.Size ?? 0, BiggestPool = biggest?.Name,
            Sites = parsed.Where(h => h.Site is not null).ToDictionary(h => h.Name, h => h.Site!, StringComparer.Ordinal), SitesRule = sitesRule
        };
    }

    private static NodeRemovalCeph CephFacts(CephRead ceph, string node) => new()
    {
        Installed = ceph.Installed, Error = ceph.Error, Osds = ceph.OsdsByHost.GetValueOrDefault(node) ?? [], Monitor = ceph.Monitors.Contains(node),
        Manager = ceph.Managers.Contains(node), Mds = ceph.Mds.Contains(node),
        Monitors = ceph.Monitors.Count, MonitorsInQuorum = ceph.MonitorsInQuorum.Count, MonitorInQuorum = ceph.MonitorsInQuorum.Contains(node),
        ManagersAfter = ceph.Managers.Count(m => m != node),
        MdsActive = ceph.MdsUp.Any(m => m.Active && (m.Host == node || m.Name == node)),
        MdsUpAfter = ceph.MdsUp.Count(m => m.Host != node && m.Name != node),
        HostsAfter = ceph.OsdsByHost.Count(h => h.Key != node && h.Value.Count > 0), OsdsAfter = ceph.OsdsByHost.Where(h => h.Key != node).Sum(h => h.Value.Count),
        MaxPoolSize = ceph.MaxPoolSize, BiggestPool = ceph.BiggestPool, Site = ceph.Sites.GetValueOrDefault(node), SitesRule = ceph.SitesRule,
        SiteHostsAfter = ceph.Sites.GetValueOrDefault(node) is { } site
            ? ceph.OsdsByHost.Count(h => h.Key != node && h.Value.Count > 0 && ceph.Sites.GetValueOrDefault(h.Key) == site)
            : 0
    };

    private static NodeRemovalVotes VotesOf(IReadOnlyList<(string Node, int Votes, bool Online)> votes, string node) => new(
        votes.Where(v => v.Node == node).Sum(v => v.Votes), votes.Where(v => v.Node != node).Sum(v => v.Votes),
        votes.Where(v => v.Node != node && v.Online).Sum(v => v.Votes));

    /// <summary>
    ///     Quorum read again just before the stop and before the removal: the moves and Ceph may have lasted hours, another node may have gone down.
    ///     Lost or unknown: refused, audited.
    /// </summary>
    private async Task EnsureQuorumAsync(RemovalRun run, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var nodes = await inventory.GetNodesAsync(run.Datacenter, ct);
        var counted = maintenances.ForQuorum(run.Datacenter.Id, nodes, run.Node);
        var reader = clients.CreateReader(run.Datacenter);
        var (quorum, votes) = await ClusterFacts.ReadQuorumVotesAsync(reader, counted, ct);
        var facts = new NodeRemovalFacts
        {
            DatacenterId = run.Datacenter.Id, Node = run.Node, Online = nodes.Any(n => n.Online && n.Name == run.Node), ClusterNodes = nodes.Count,
            Votes = VotesOf(votes, run.Node), Quorate = await ReadQuorateAsync(reader, ct), QDevice = quorum.QDevice
        };
        if (NodeRemovalRules.QuorumRefusal(facts) is { } reason)
            throw await RefuseAsync(run.Datacenter, run.User, run.Node, ApiException.InvalidState(NodeRemovalRules.Refused(run.Node, [reason])));
    }

    /// <summary>Cluster quorum now (cluster/status); null: unreadable.</summary>
    private static async Task<bool?> ReadQuorateAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return InventoryMapper.Cluster(await reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct)).Quorate;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ the job

    /// <summary>Subtasks: check, then one per step of the plan, in its order; each computes its steps when it starts.</summary>
    private List<JobPhase> Phases(RemovalRun run, NodeRemovalPlanDto plan)
    {
        var phases = new List<JobPhase> { JobPhase.Of(Messages.NodeRemoval_Phase_Check, [Guarded(CheckStep(run))]) };
        foreach (var step in plan.Steps)
        {
            phases.Add(step.Kind switch
            {
                NodeRemovalStepKind.Ha => new JobPhase(step.Label, ct => PlanHaAsync(run, ct)),
                NodeRemovalStepKind.MoveGuests => new JobPhase(step.Label, ct => PlanMovesAsync(run, ct),
                    (int)Math.Max(1, settings.GetInteger(OperationsSettings.MigrationParallelMax))) { GuestMoves = 0 },
                NodeRemovalStepKind.RecoverGuests => new JobPhase(step.Label, ct => PlanDeadGuestsAsync(run, lost: false, ct)) { GuestMoves = 0 },
                NodeRemovalStepKind.DropLost => new JobPhase(step.Label, ct => PlanDeadGuestsAsync(run, lost: true, ct)),
                NodeRemovalStepKind.Ceph => new JobPhase(step.Label, ct => PlanCephAsync(run, ct)),
                NodeRemovalStepKind.Config => new JobPhase(step.Label, ct => PlanConfigAsync(run, ct)),
                NodeRemovalStepKind.Shutdown => JobPhase.Of(step.Label, PlanShutdown(run)),
                NodeRemovalStepKind.Delnode => JobPhase.Of(step.Label, [Guarded(DelnodeStep(run))]),
                _ => JobPhase.Of(step.Label, [Guarded(TracesStep(run))])
            });
        }

        return phases;
    }

    /// <summary>Step run alone, the rest of its subtask stopped if it fails.</summary>
    private static JobStep Guarded(JobStep step) => step with { Guard = true };

    private static IReadOnlyList<JobStep> Sequential(IEnumerable<JobStep> steps) => steps.Select(Guarded).ToList();

    /// <summary>
    ///     Everything read again when the job starts: a refusal that appeared since the click (quorum, Ceph) stops everything, audited; a VM
    ///     without a host too.
    /// </summary>
    private JobStep CheckStep(RemovalRun run) => new(Messages.NodeRemoval_Phase_Check, async (context, ct) =>
    {
        var cluster = await ReadClusterAsync(run.Datacenter, ct);
        var (facts, _) = await FactsAsync(run.Datacenter, cluster, run.Node, run.User, context.JobId, ct);
        var reasons = NodeRemovalRules.Refusals(facts).ToList();
        if (facts.Off is { Answers.Count: 0 } off && NodeRemovalRules.OffRefusal(run.Node, off, run.PoweredOff) is { } unproven)
            reasons.Add(unproven);
        if (facts.Online)
        {
            reasons.AddRange(facts.Guests.Where(g => g.Target is null)
                .Select(g => F(Messages.NodeRemoval_Stuck, ObjectList.Block(Words.Labeled(g.Display, g.Problem ?? Messages.NodeRemoval_NoTarget)))));
        }
        else
        {
            // A lost VM that was not named on the page at launch: nothing is deleted without having been shown.
            var lost = facts.Guests.Where(g => g.Lost && !run.LostAtLaunch.Contains(g.VmId)).Select(g => g.Display).ToList();
            if (lost.Count > 0)
                reasons.Add(F(Messages.NodeRemoval_Stuck, ObjectList.Block(lost)));
        }

        if (reasons.Count > 0)
            throw await RefuseAsync(run.Datacenter, run.User, run.Node, ApiException.InvalidState(NodeRemovalRules.Refused(run.Node, reasons)));

        await context.ReportAsync(Messages.NodeRemoval_Checked);
        return null;
    });

    /// <summary>
    ///     The node tried again just before a write that supposes it powered off (its VMs given to others or erased, delnode): one answer stops the job,
    ///     audited. A node that this job shut down has already been proven stopped: only its network is tried.
    /// </summary>
    private async Task EnsureOffAsync(RemovalRun run, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var off = await offProbe.ReadAsync(run.Datacenter, await inventory.GetNodesAsync(run.Datacenter, ct), run.Node, card: !run.Online, ct);
        if (NodeRemovalRules.OffRefusal(run.Node, off, run.Online || run.PoweredOff) is { } reason)
            throw await RefuseAsync(run.Datacenter, run.User, run.Node, ApiException.InvalidState(NodeRemovalRules.Refused(run.Node, [reason])));
    }

    // --- HA

    private async Task<IReadOnlyList<JobStep>> PlanHaAsync(RemovalRun run, CancellationToken ct)
    {
        var reader = clients.CreateReader(run.Datacenter);
        var (entries, error) = await ReadHaAsync(reader, ct);
        if (entries is null)
            throw ApiException.InvalidState(F(Messages.NodeRemoval_HaUnreadable, error));
        var resources = await OptionalAsync(() => reader.GetAsync<List<PveHaResourceEntry>>("cluster/ha/resources", ct: ct)) ?? [];
        var steps = new List<JobStep>();
        foreach (var entry in entries.Where(e => NodeRemovalRules.Cites(e.Nodes, run.Node)))
        {
            var rest = NodeRemovalRules.WithoutNode(entry.Nodes, run.Node);
            var label = F(rest is null ? Messages.NodeRemoval_Ha_Deleted : Messages.NodeRemoval_Ha_Left,
                F(entry.Rule ? Messages.N3_Ha_RuleLabel : Messages.N3_Ha_GroupLabel, entry.Name), run.Node);
            var path = $"cluster/ha/{(entry.Rule ? "rules" : "groups")}/{Uri.EscapeDataString(entry.Name)}";
            steps.Add(new JobStep(label, async (_, token) =>
            {
                if (rest is not null)
                {
                    var form = new Dictionary<string, string?> { ["nodes"] = rest };
                    if (entry.Rule)
                        form["type"] = "node-affinity";
                    return await WriteAsync(run, $"PUT {path} nodes={rest}", w => w.PutAsync(path, form, token));
                }

                // Empty group: its resources leave it first (Proxmox refuses to delete a group in use).
                if (!entry.Rule)
                {
                    foreach (var resource in resources.Where(r => r.Group == entry.Name))
                    {
                        var resourcePath = $"cluster/ha/resources/{Uri.EscapeDataString(resource.Sid)}";
                        await WriteAsync(run, $"PUT {resourcePath} delete=group",
                            w => w.PutAsync(resourcePath, new Dictionary<string, string?> { ["delete"] = "group" }, token));
                    }
                }

                return await WriteAsync(run, $"DELETE {path}", w => w.DeleteAsync(path, ct: token));
            }));
        }

        return steps.Count > 0 ? Sequential(steps) : [HaMaintenanceSteps.Info(Messages.NodeRemoval_Step_Ha, Messages.NodeRemoval_Config_Nothing)];
    }

    // --- VMs of an online node

    private async Task<IReadOnlyList<JobStep>> PlanMovesAsync(RemovalRun run, CancellationToken ct)
    {
        var cluster = await ReadClusterAsync(run.Datacenter, ct);
        var guests = await OnlineGuestsAsync(run.Datacenter, cluster, run.Node, ct);
        var same = await moves.ConfirmAsync(run.Datacenter, [.. guests.Select(g => g.VmId)], ct);
        var steps = guests.Select(g =>
        {
            var label = $"{g.Display} ({g.VmId}) {run.Node} → {g.Target ?? "?"}";
            return g.Target is { } target
                ? moves.Move(run.Datacenter, run.User, run.Node, g.VmId, label, target, evacuate: true, remember: false, sameGuest: same(g.VmId))
                : new JobStep(label, (_, _) => throw ApiException.InvalidState(F(Messages.NodeRemoval_Stuck, ObjectList.Block(g.Problem ?? Messages.NodeRemoval_NoTarget))));
        }).ToList();
        steps.Add(new JobStep(F(Messages.NodeRemoval_Step_GuestsCheck, run.Node), (context, token) => EmptyCheckAsync(run, context, token)) { Closing = true });
        return steps;
    }

    /// <summary>No VM or container left (templates included) on the node, read again: otherwise the step fails and the job stops.</summary>
    private async Task<string?> EmptyCheckAsync(RemovalRun run, JobStepContext context, CancellationToken ct)
    {
        await EnsureEmptyAsync(run, ct);
        await context.ReportAsync(F(Messages.NodeRemoval_GuestsGone, run.Node));
        return null;
    }

    /// <summary>
    ///     Online node read again as empty: after the moves, but also before its first OSD leaves and before its shutdown, hours later sometimes (a VM
    ///     created or migrated there from Proxmox in the meantime is never cut).
    /// </summary>
    private async Task EnsureEmptyAsync(RemovalRun run, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var left = (await inventory.GetGuestsAsync(run.Datacenter, ct)).Where(g => g.Node == run.Node).OrderBy(g => g.VmId).ToList();
        if (left.Count > 0)
            throw ApiException.InvalidState(F(Messages.NodeRemoval_GuestsLeft, run.Node, ObjectList.Block(left.Select(g => $"{g.Name} ({g.VmId})"))));
    }

    // --- VMs of a dead node

    /// <summary>
    ///     Configuration read again at start: VMs on shared storage taken over (conf-move) or VMs lost (removed from HA, conf-drop), only
    ///     those named on the page at launch; then the check.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanDeadGuestsAsync(RemovalRun run, bool lost, CancellationToken ct)
    {
        await EnsureOffAsync(run, ct);
        var runner = await RunnerAsync(run, ct);
        var cluster = await ReadClusterAsync(run.Datacenter, ct);
        // Replications read again (unreadable: the error stops the job, nothing is erased): a VM that has a copy is neither moved nor erased.
        var replications = await clients.CreateReader(run.Datacenter).GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        var (guests, error) = await DeadGuestsAsync(run.Datacenter, cluster, run.Node, runner, run.User, replications, ct);
        if (error is not null)
            throw ApiException.InvalidState(F(Messages.NodeRemoval_GuestsUnreadable, run.Node, error));
        if (NodeRemovalRules.CopyRefusals(guests).ToList() is { Count: > 0 } copies)
            throw ApiException.InvalidState(NodeRemovalRules.Refused(run.Node, copies));
        var steps = new List<JobStep>();
        foreach (var guest in guests.Where(g => g.Lost == lost))
        {
            if (!lost)
            {
                var target = guest.Target ?? throw ApiException.InvalidState(Messages.NodeRemoval_NoOnlineTarget);
                var argument = NodeSshRules.ConfMoveArgument(run.Node, guest.VmId, target, runner)
                               ?? throw ApiException.Validation(F(Messages.Maintenance_NodeNotFound, run.Node, run.Datacenter.Name));
                steps.Add(new JobStep($"{guest.Display} ({guest.VmId}) → {target}",
                    (context, token) => ShellAsync(run, runner, NodeSshCommand.ConfMove, argument, context, token)));
                continue;
            }

            if (!run.LostAtLaunch.Contains(guest.VmId))
                throw ApiException.InvalidState(F(Messages.NodeRemoval_Stuck, ObjectList.Block(guest.Display)));
            var drop = NodeSshRules.ConfDropArgument(run.Node, guest.VmId, runner)
                       ?? throw ApiException.Validation(F(Messages.Maintenance_NodeNotFound, run.Node, run.Datacenter.Name));
            steps.Add(new JobStep(F(Messages.NodeRemoval_Job_Drop, guest.Display, guest.VmId), async (context, token) =>
            {
                // HA resource of a lost VM: removed first (HA would still look for it). HA unreadable: its configuration stays.
                var sid = NodeRemovalRules.Sid(guest);
                List<PveHaResourceEntry> resources;
                try
                {
                    resources = await clients.CreateReader(run.Datacenter).GetAsync<List<PveHaResourceEntry>>("cluster/ha/resources", ct: token);
                }
                catch (ApiException ex)
                {
                    throw ApiException.InvalidState(F(Messages.NodeRemoval_HaUnreadable, ex.Message));
                }

                if (resources.Any(r => r.Sid == sid))
                {
                    var path = $"cluster/ha/resources/{Uri.EscapeDataString(sid)}";
                    await WriteAsync(run, $"DELETE {path}", w => w.DeleteAsync(path, ct: token));
                    await context.ReportAsync(F(Messages.NodeRemoval_Job_HaResource, sid));
                }

                return await ShellAsync(run, runner, NodeSshCommand.ConfDrop, drop, context, token);
            }));
        }

        steps.Add(new JobStep(F(Messages.NodeRemoval_Step_GuestsCheck, run.Node), async (context, token) =>
        {
            var (confs, readError) = await GuestConfsAsync(run.Datacenter, runner, run.Node, run.User, token);
            if (readError is not null)
                throw ApiException.InvalidState(F(Messages.NodeRemoval_GuestsUnreadable, run.Node, readError));
            var storages = (await inventory.GetStoragesAsync(run.Datacenter, token)).GroupBy(s => s.Storage, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var left = confs.Where(c => lost || GuestLocalityRules.Analyze(c.Type, c.Config, storages, []).LocalStorages.Count == 0).Select(c => c.VmId).ToList();
            inventory.Invalidate(run.Datacenter.Id);
            if (left.Count > 0)
                throw ApiException.InvalidState(F(Messages.NodeRemoval_GuestsLeft, run.Node, ObjectList.Block(left)));
            await context.ReportAsync(F(Messages.NodeRemoval_GuestsGone, run.Node));
            return null;
        }));
        return Sequential(steps);
    }

    // --- Ceph

    private async Task<IReadOnlyList<JobStep>> PlanCephAsync(RemovalRun run, CancellationToken ct)
    {
        if (run.Online)
            await EnsureEmptyAsync(run, ct);
        var cluster = await ReadClusterAsync(run.Datacenter, ct);
        var ceph = CephFacts(cluster.Ceph, run.Node);
        if (ceph.Error is { } error)
            throw ApiException.InvalidState(F(Messages.NodeRemoval_CephUnreadable, error));
        if (NodeRemovalRules.CephDaemonsRefusal(ceph, run.Node, run.Online) is { } kept)
            throw ApiException.InvalidState(kept);
        var runner = await RunnerAsync(run, ct);
        // Cluster commands (out, safety) run through an online node: the node itself if it is, otherwise the one of the SSH commands.
        var live = run.Online ? run.Node : runner;
        var steps = new List<JobStep>();
        foreach (var id in ceph.Osds.Order())
        {
            var name = CephSetupRules.OsdName(id);
            var label = F(Messages.NodeRemoval_Job_OsdOut, name);
            steps.Add(new JobStep(label, (_, token) => WriteAsync(run, label,
                w => w.PostAsync($"nodes/{live}/ceph/osd/{id.ToString(CultureInfo.InvariantCulture)}/out", null, token))));
        }

        if (ceph.Osds.Count > 0)
        {
            var hours = Math.Max(1, settings.GetInteger(CephSettings.OsdSafeHours));
            steps.Add(new JobStep(Messages.NodeRemoval_Job_Rebalance, (context, token) => RebalanceAsync(run, live, ceph.Osds, context, token))
            {
                MaxDuration = TimeSpan.FromHours(hours + 1)
            });
        }

        foreach (var id in ceph.Osds.Order())
        {
            var name = CephSetupRules.OsdName(id);
            if (run.Online)
            {
                var stop = F(Messages.NodeRemoval_Job_OsdStop, name);
                steps.Add(new JobStep(stop, (_, token) => WriteAsync(run, stop,
                    w => w.PostAsync($"nodes/{run.Node}/ceph/stop", [new("service", name)], token))));
            }

            var argument = NodeSshRules.OsdIdArgument(id) ?? throw ApiException.Validation(name);
            steps.Add(new JobStep(F(Messages.NodeRemoval_Job_OsdPurge, name), async (context, token) =>
            {
                await WaitDownAsync(run, id, context, token);
                return await ShellAsync(run, runner, NodeSshCommand.OsdPurge, argument, context, token);
            }));
        }

        // Monitor, manager, MDS of an online node removed through the API; those of a dead node, by "node-forget" after delnode.
        if (run.Online)
        {
            var daemons = new List<(bool Present, string Kind, string Id)> { (ceph.Monitor, "mon", run.Node), (ceph.Manager, "mgr", run.Node), (ceph.Mds, "mds", run.Node) };
            foreach (var (_, kind, id) in daemons.Where(d => d.Present))
            {
                var label = F(Messages.NodeRemoval_Job_Daemon, $"{kind}.{id}");
                steps.Add(new JobStep(label, async (_, token) =>
                {
                    // Read again just before: the rebalancing may have lasted hours, another monitor or MDS may have gone down in between.
                    var fresh = CephFacts((await ReadClusterAsync(run.Datacenter, token)).Ceph, run.Node);
                    if (fresh.Error is { } unreadable)
                        throw ApiException.InvalidState(F(Messages.NodeRemoval_CephUnreadable, unreadable));
                    if (NodeRemovalRules.CephDaemonsRefusal(fresh, run.Node, run.Online) is { } refusal)
                        throw ApiException.InvalidState(refusal);
                    return await WriteAsync(run, label, w => w.DeleteAsync($"nodes/{run.Node}/ceph/{kind}/{Uri.EscapeDataString(id)}", ct: token));
                }));
            }
        }

        return steps.Count > 0 ? Sequential(steps) : [HaMaintenanceSteps.Info(Messages.NodeRemoval_Step_Ceph, Messages.NodeRemoval_Config_Nothing)];
    }

    /// <summary>
    ///     Awaited rebalancing: all PGs active and clean, and each removed OSD safe to delete according to Ceph (cmd-safety), read again at
    ///     the check interval, at most the "ceph.osd.attente" delay: beyond that the step fails, nothing is purged.
    /// </summary>
    private async Task<string?> RebalanceAsync(RemovalRun run, string live, IReadOnlyList<int> osds, JobStepContext context, CancellationToken ct)
    {
        var hours = Math.Max(1, settings.GetInteger(CephSettings.OsdSafeHours));
        await waiter.WaitAsync(context, TimeSpan.FromHours(hours), F(Messages.NodeRemoval_Rebalance_Timeout, hours), async token =>
        {
            var reader = clients.CreateReader(run.Datacenter);
            var snapshot = await CephReader.ReadAsync(reader, await inventory.GetNodesAsync(run.Datacenter, token), CephParts.Status, token);
            if (!snapshot.Installed)
                return (false, snapshot.Error ?? Messages.Maintenance_Ceph_Unreadable);
            var pgs = CephStatusParser.Pgs(snapshot.Status);
            if (pgs.Total > 0 && pgs.Clean < pgs.Total)
                return (false, F(Messages.NodeRemoval_Rebalance_Pgs, pgs.Clean, pgs.Total));
            foreach (var id in osds)
            {
                var query = new Dictionary<string, string?> { ["service"] = "osd", ["id"] = id.ToString(CultureInfo.InvariantCulture), ["action"] = "destroy" };
                var safety = await reader.GetAsync<JsonElement>($"nodes/{live}/ceph/cmd-safety", query, token);
                var safe = JsonRead.Prop(safety, "safe") is { } value && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.Number && value.GetInt32() == 1));
                if (!safe)
                    return (false, F(Messages.NodeRemoval_Rebalance_Osd, CephSetupRules.OsdName(id), JsonRead.Text(JsonRead.Prop(safety, "status")) ?? "?"));
            }

            return (true, F(Messages.NodeRemoval_Rebalance_Done, pgs.Total));
        }, ct);
        return null;
    }

    /// <summary>OSD seen stopped ("down") before its purge, at most "ceph.osd.retour" seconds (the script refuses a running OSD).</summary>
    private Task WaitDownAsync(RemovalRun run, int osdId, JobStepContext context, CancellationToken ct) =>
        waiter.WaitAsync(context, TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(CephSettings.OsdBackSeconds))),
            F(Messages.NodeRemoval_Rebalance_Osd, CephSetupRules.OsdName(osdId), "up"), async token =>
            {
                // The OSD tree alone, without reading the whole cluster again or emptying the datacenter caches at each pass.
                var snapshot = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), await inventory.GetNodesAsync(run.Datacenter, token), CephParts.OsdTree,
                    token);
                if (!snapshot.Installed)
                    return (false, "");
                var osd = snapshot.OsdTree is { } tree ? CephOsdTreeParser.Parse(tree, "").Hosts.SelectMany(h => h.Osds).FirstOrDefault(o => o.Id == osdId) : null;
                return (osd is null || !osd.Up, "");
            }, ct, reportDone: false);

    // --- storage.cfg and replications

    private async Task<IReadOnlyList<JobStep>> PlanConfigAsync(RemovalRun run, CancellationToken ct)
    {
        var reader = clients.CreateReader(run.Datacenter);
        var storages = await reader.GetAsync<List<PveStorageConfig>>("storage", ct: ct);
        var replications = await reader.GetAsync<List<PveReplicationJob>>("cluster/replication", ct: ct);
        var steps = new List<JobStep>();
        foreach (var change in NodeRemovalRules.StorageChanges(storages.Select(s => new NodeRemovalStorage(s.Storage, s.Nodes)), run.Node))
        {
            var path = $"storage/{Uri.EscapeDataString(change.Storage)}";
            steps.Add(change.Remove
                ? new JobStep(F(Messages.NodeRemoval_Config_StorageRemoved, change.Storage), (_, token) => WriteAsync(run, $"DELETE {path}", w => w.DeleteAsync(path, ct: token)))
                : new JobStep(F(Messages.NodeRemoval_Config_StorageLeft, change.Storage, run.Node), (_, token) => WriteAsync(run, $"PUT {path} nodes={change.Nodes}",
                    w => w.PutAsync(path, new Dictionary<string, string?> { ["nodes"] = change.Nodes }, token))));
        }

        foreach (var job in NodeRemovalRules.ReplicationsToDrop(replications.Select(r => new NodeRemovalReplication(r.Id, r.Source, r.Target)), run.Node, run.Online))
        {
            // force=1: the configuration only (the node that held the copies is leaving, nothing to clean on it).
            var path = $"cluster/replication/{Uri.EscapeDataString(job.Id)}";
            steps.Add(new JobStep(F(Messages.NodeRemoval_Config_Replication, job.Id), (_, token) => WriteAsync(run, $"DELETE {path} force=1",
                w => w.DeleteAsync(path, new Dictionary<string, string?> { ["force"] = "1" }, token))));
        }

        return steps.Count > 0 ? Sequential(steps) : [HaMaintenanceSteps.Info(Messages.NodeRemoval_Step_Config, Messages.NodeRemoval_Config_Nothing)];
    }

    // --- shutdown, delnode, traces

    /// <summary>
    ///     Shutdown requested through the API (Sys.PowerMgmt; without it, by hand), then the node awaited offline ("maintenance.noeud.arret").
    /// </summary>
    private IReadOnlyList<JobStep> PlanShutdown(RemovalRun run) => Sequential(
    [
        new JobStep(F(Messages.Maintenance_Step_NodeShutdown, run.Node), async (context, ct) =>
        {
            await EnsureEmptyAsync(run, ct);
            await EnsureQuorumAsync(run, ct);
            if (await PendingNetwork.RefusalAsync(clients.CreateReader(run.Datacenter), run.Node, ct) is { } pendingNetwork)
                throw ApiException.InvalidState(pendingNetwork);
            var before = await NodeAsync(run, ct);
            run.StopWatch = await waiter.WatchAsync(before?.Ip is { Length: > 0 } ip ? ip : run.Node, ct);
            run.UptimeBefore = Math.Max(1, before?.UptimeSeconds ?? 0);
            try
            {
                await WriteAsync(run, F(Messages.NodeRemoval_Title, run.Node), w => w.PostAsync($"nodes/{run.Node}/status",
                    new Dictionary<string, string?> { ["command"] = "shutdown" }, ct), AuditActions.NodeShutdown, track: false);
            }
            catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403)
            {
                throw new JobManualActionRequiredException(new JobManualAction(
                    F(Messages.Maintenance_MissingPrivilege, run.Datacenter.Name, "Sys.PowerMgmt", run.Node, ex.Message), "shutdown -h now", CanSkip: false)
                {
                    Detect = async token => NodeRebootRules.IsConfirmed(await run.StopWatch!.ObserveAsync(await NodeAsync(run, token), run.UptimeBefore, token))
                });
            }

            await context.ReportAsync(F(Messages.Maintenance_WaitDown_Waiting, run.Node));
            return null;
        }),
        new JobStep(F(Messages.Maintenance_Step_WaitDown, run.Node), async (context, ct) =>
        {
            // Shutdown proven by the probe or the uptime, not by the cluster's "offline" alone (see NodeRebootRules).
            var watch = run.StopWatch ??= await waiter.WatchAsync(run.Node, ct);
            await waiter.WaitStoppedAsync(context, run.Node, run.UptimeBefore, watch, t => NodeAsync(run, t), ct);
            return null;
        })
    ]);

    private JobStep DelnodeStep(RemovalRun run) => new(NodeRemovalRules.DelnodeCommand(run.Node), async (context, ct) =>
    {
        var runner = await RunnerAsync(run, ct);
        var argument = NodeSshRules.DelnodeArgument(run.Node, runner) ?? throw ApiException.Validation(F(Messages.Maintenance_NodeNotFound, run.Node, run.Datacenter.Name));
        await EnsureOffAsync(run, ct);
        await EnsureQuorumAsync(run, ct);
        await context.ReportAsync(F(Messages.NodeRemoval_Step, run.Node, runner));
        await ShellAsync(run, runner, NodeSshCommand.Delnode, argument, context, ct);
        logger.LogInformation("Nœud {Node} retiré du cluster {Datacenter} (pvecm delnode depuis {Runner})", run.Node, run.Datacenter.Name, runner);
        await context.ReportAsync(F(Messages.NodeRemoval_Done, run.Node));
        return null;
    });

    private JobStep TracesStep(RemovalRun run) => new(Messages.NodeRemoval_Step_Traces, async (context, ct) =>
    {
        var runner = await RunnerAsync(run, ct);
        var argument = NodeSshRules.DelnodeArgument(run.Node, runner) ?? throw ApiException.Validation(F(Messages.Maintenance_NodeNotFound, run.Node, run.Datacenter.Name));
        await ShellAsync(run, runner, NodeSshCommand.NodeForget, argument, context, ct);
        await context.ReportAsync(F(Messages.NodeRemoval_TracesDone, run.Node));
        return null;
    });

    // --- aides

    /// <summary>
    ///     Node of the SSH commands, chosen on the current state (another may have taken over); none: the step fails with the reason.
    /// </summary>
    private async Task<string> RunnerAsync(RemovalRun run, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var nodes = await inventory.GetNodesAsync(run.Datacenter, ct);
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = hasKey ? await ssh.JoinedAsync(run.Datacenter.Id, ct) : new Dictionary<string, int?>(StringComparer.Ordinal);
        var (runner, problem) = NodeRemovalRules.ChooseRunner(run.Node, nodes.Select(n => (n.Name, n.Online)).ToList(), hasKey, joined);
        return runner ?? throw ApiException.InvalidState(problem ?? Messages.NodeRemoval_NoRunner);
    }

    /// <summary>
    ///     Script command run on <paramref name="runner" /> (arming veto, audit by <see cref="NodeSshService" />); on failure, the step fails.
    /// </summary>
    private async Task<string?> ShellAsync(RemovalRun run, string runner, NodeSshCommand command, string argument, JobStepContext context, CancellationToken ct)
    {
        var result = await ssh.RunAsync(run.Datacenter, runner, command, run.User, lines => context.AppendOutputAsync(lines), ct, argument);
        inventory.Invalidate(run.Datacenter.Id);
        if (!result.Success)
            throw ApiException.InvalidState(F(Messages.NodeRemoval_Failed, NodeSshRules.Wire(command, argument), runner, LastLine(result) ?? result.Error));
        return null;
    }

    private static string? LastLine(NodeSshRun run) =>
        run.Tail?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    /// <summary>
    ///     Write through the armed client (arming veto), audited on success as on failure on the removed node; a launched task is followed
    ///     (task banner) and the job waits for its end.
    /// </summary>
    private async Task<string?> WriteAsync(RemovalRun run, string details, Func<ProxmoxClient, Task<string?>> write, string action = AuditActions.NodeRemove,
        bool track = true)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = run.Node, Datacenter = run.Datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(run.Datacenter, run.User));
            await audit.LogAsync(run.User, action, AuditEntityTypes.Node, run.Node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null && track)
            {
                await tracker.TrackAsync(run.Datacenter, upid, $"{run.Node} : {details}", run.User);
                return upid;
            }

            return null;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(run.User, action, AuditEntityTypes.Node, run.Node,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    private async Task<NodeSummary?> NodeAsync(RemovalRun run, CancellationToken ct)
    {
        try
        {
            inventory.Invalidate(run.Datacenter.Id);
            return (await inventory.GetNodesAsync(run.Datacenter, ct)).FirstOrDefault(n => n.Name == run.Node);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>
    ///     A launched removal: datacenter, requester, node, online at launch, lost VMs named on the page, power-off confirmed by the person when
    ///     nothing proved it.
    /// </summary>
    private sealed record RemovalRun(DatacenterRecord Datacenter, AppUser User, string Node, bool Online, IReadOnlySet<int> LostAtLaunch, bool PoweredOff)
    {
        /// <summary>
        ///     Probe and uptime of the node just before its shutdown: the shutdown is only observed by proof (<see cref="NodeRebootRules" />).
        /// </summary>
        public NodeStopWatch? StopWatch { get; set; }

        public long UptimeBefore { get; set; }
    }

    private sealed record ClusterRead(IReadOnlyList<NodeSummary> Nodes, IReadOnlyList<GuestSummary> Guests, CephRead Ceph);

    private sealed record CephRead
    {
        public bool Installed { get; init; }
        public string? Error { get; init; }

        /// <summary>Node that answered (null: Ceph absent or unreadable).</summary>
        public string? Node { get; init; }

        public IReadOnlyDictionary<string, IReadOnlyList<int>> OsdsByHost { get; init; } = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        public IReadOnlySet<string> Monitors { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlySet<string> Managers { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlySet<string> Mds { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlySet<string> MonitorsInQuorum { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>MDS in service ("up:…"): host, name, active.</summary>
        public IReadOnlyList<(string? Host, string? Name, bool Active)> MdsUp { get; init; } = [];

        public int MaxPoolSize { get; init; }
        public string? BiggestPool { get; init; }

        /// <summary>Site of each Ceph node placed in a site.</summary>
        public IReadOnlyDictionary<string, string> Sites { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>A replicated pool spreads its copies across sites.</summary>
        public bool SitesRule { get; init; }
    }
}
