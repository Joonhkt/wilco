using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A VM or container of the node to remove, and what the removal will do with it.</summary>
public sealed record NodeRemovalGuest
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public bool Running { get; init; }
    public bool Template { get; init; }
    public bool HaManaged { get; init; }

    /// <summary>Destination node (migration, or configuration moved for a dead node); null: lost or with no destination.</summary>
    public string? Target { get; init; }

    /// <summary>Dead node: non-shared storages of its disks (non-empty: VM lost).</summary>
    public IReadOnlyList<string> LocalStorages { get; init; } = [];

    /// <summary>Online node: why it cannot leave (space, snapshot), null otherwise.</summary>
    public string? Problem { get; init; }

    /// <summary>
    ///     Dead node: its local disks have, or may have, a copy on an online node. wilco does not take it over (the script of the nodes only moves a VM on
    ///     shared disks) and never erases it: each reason says where the copy is and what to do, and the removal waits.
    /// </summary>
    public IReadOnlyList<MoveReason> Copies { get; init; } = [];

    /// <summary>Dead node: local disk without any copy on an online node, the VM is lost.</summary>
    public bool Lost => LocalStorages.Count > 0 && Copies.Count == 0;

    public string Display => string.IsNullOrEmpty(Name) ? VmId.ToString(CultureInfo.InvariantCulture) : Name;
}

/// <summary>HA group (PVE 8) or node affinity rule (PVE 9) that names the node, with its node list ("pve1:2,pve2:1").</summary>
public sealed record NodeRemovalHaEntry(string Name, bool Rule, string? Nodes);

/// <summary>HA resource ("vm:104") and its group (PVE 8).</summary>
public sealed record NodeRemovalHaResource(string Sid, string? Group);

/// <summary>Storage in storage.cfg restricted to nodes (nodes=…) including this one.</summary>
public sealed record NodeRemovalStorage(string Storage, string? Nodes);

/// <summary>Replication job: number ("100-0"), source node, target node.</summary>
public sealed record NodeRemovalReplication(string Id, string? Source, string? Target);

/// <summary>Ceph as seen for the removal: OSDs and services of the node, what remains without it, the largest pool size.</summary>
public sealed record NodeRemovalCeph
{
    public bool Installed { get; init; }

    /// <summary>Ceph unreadable: the reason.</summary>
    public string? Error { get; init; }

    public IReadOnlyList<int> Osds { get; init; } = [];
    public bool Monitor { get; init; }
    public bool Manager { get; init; }
    public bool Mds { get; init; }

    /// <summary>Monitors in the monmap (node included).</summary>
    public int Monitors { get; init; }

    /// <summary>Monitors in quorum (node included if it is).</summary>
    public int MonitorsInQuorum { get; init; }

    /// <summary>The node's monitor is in quorum.</summary>
    public bool MonitorInQuorum { get; init; }

    /// <summary>Managers (active or standby) on the other nodes.</summary>
    public int ManagersAfter { get; init; }

    /// <summary>An MDS of the node serves a CephFS ("up:active").</summary>
    public bool MdsActive { get; init; }

    /// <summary>MDS in service ("up:…") on the other nodes.</summary>
    public int MdsUpAfter { get; init; }

    /// <summary>Other nodes that carry at least one OSD.</summary>
    public int HostsAfter { get; init; }

    /// <summary>OSDs of the other nodes.</summary>
    public int OsdsAfter { get; init; }

    /// <summary>Largest number of copies of a pool (size), 0: no pool.</summary>
    public int MaxPoolSize { get; init; }

    public string? BiggestPool { get; init; }

    /// <summary>Ceph site of the node (datacenter bucket); null: outside any site.</summary>
    public string? Site { get; init; }

    /// <summary>Other OSD-carrying nodes of the same site.</summary>
    public int SiteHostsAfter { get; init; }

    /// <summary>A replicated pool is on a rule that spreads its copies across the sites.</summary>
    public bool SitesRule { get; init; }

    /// <summary>Something of Ceph is on the node.</summary>
    public bool Present => Installed && (Osds.Count > 0 || Monitor || Manager || Mds);
}

/// <summary>Quorum votes (corosync.conf): those of the node, those of the others, and those of the others that are online.</summary>
public sealed record NodeRemovalVotes(int Node, int Others, int OnlineOthers);

/// <summary>What the API read before removing a node from the cluster.</summary>
public sealed record NodeRemovalFacts
{
    public required string DatacenterId { get; init; }
    public required string Node { get; init; }
    public bool Online { get; init; }
    public IReadOnlyList<NodeRemovalGuest> Guests { get; init; } = [];

    /// <summary>Dead node: configurations of its VMs unreadable (SSH key), the reason.</summary>
    public string? GuestsError { get; init; }

    /// <summary>HA groups and rules that name the node; null: HA unreadable.</summary>
    public IReadOnlyList<NodeRemovalHaEntry>? Ha { get; init; } = [];

    public string? HaError { get; init; }

    /// <summary>HA resources of the cluster (none if unreadable: see <see cref="NodeRemovalGuest.HaManaged" />).</summary>
    public IReadOnlyList<NodeRemovalHaResource> HaResources { get; init; } = [];

    /// <summary>The removal is signed with a passkey, which names each object that it changes.</summary>
    public bool Passkey { get; init; }

    public NodeRemovalCeph Ceph { get; init; } = new();
    /// <summary>Scheduled backups restricted to the node ("node=" in jobs.cfg); null: unreadable.</summary>
    public IReadOnlyList<string>? PinnedBackups { get; init; } = [];

    /// <summary>Storages restricted to nodes (storage.cfg); null: unreadable.</summary>
    public IReadOnlyList<NodeRemovalStorage>? Storages { get; init; } = [];

    /// <summary>Cluster replications; null: unreadable.</summary>
    public IReadOnlyList<NodeRemovalReplication>? Replications { get; init; } = [];

    /// <summary>Cluster nodes, this one included.</summary>
    public int ClusterNodes { get; init; }

    /// <summary>Other online nodes.</summary>
    public int OnlineOthers { get; init; }

    /// <summary>Votes read; null: one for each node.</summary>
    public NodeRemovalVotes? Votes { get; init; }

    /// <summary>Cluster quorum now; null: unknown.</summary>
    public bool? Quorate { get; init; }

    public QDeviceState QDevice { get; init; }

    /// <summary>Node that will run the SSH commands; null: <see cref="RunnerProblem" />.</summary>
    public string? Runner { get; init; }

    public string? RunnerProblem { get; init; }

    /// <summary>Offline node: whether it is really powered off (<see cref="NodeOffRules" />); null: online node.</summary>
    public NodeOffReading? Off { get; init; }

    /// <summary>Online node: why its shutdown is refused for a network change that waits (<see cref="PendingNetworkRules" />); null: nothing.</summary>
    public string? PendingNetwork { get; init; }
}

/// <summary>Change to storage.cfg: storage removed (only this node), or its node list without it.</summary>
public sealed record NodeRemovalStorageChange(string Storage, bool Remove, string? Nodes);

/// <summary>
///     Remove a node from the cluster (pure core, tested): the plan (steps according to the node's state), the only refusals (quorum
///     lost without it, Ceph too small without its OSDs, and whatever prevents knowing that or acting), the node that runs the SSH
///     commands, the retyped name. The API reads everything again on click and then at the start of each step; the node's script
///     runs its own checks again.
/// </summary>
public static class NodeRemovalRules
{
    /// <summary>Maximum number of names shown in the detail of a step.</summary>
    public const int MaxNames = 5;

    /// <summary>
    ///     Dead node: replication to this node has already run (its 1st synchronization creates the volumes): every local disk of the VM
    ///     ("storage:volume" in its configuration) is on the target node. No local disk, or an unreadable storage, or a single missing
    ///     disk: no whole copy.
    /// </summary>
    public static bool HasReplica(IReadOnlyCollection<string> volumes, IReadOnlyDictionary<string, IReadOnlyList<string>> present)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        ArgumentNullException.ThrowIfNull(present);
        return volumes.Count > 0 && volumes.All(v => v.Split(':', 2) is [var storage, _]
                                                    && present.TryGetValue(storage, out var ids) && ids.Contains(v, StringComparer.Ordinal));
    }

    /// <summary>Plan shown (without the job in progress, added by the API).</summary>
    public static NodeRemovalPlanDto Plan(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new NodeRemovalPlanDto
        {
            Node = facts.Node, Online = facts.Online, Steps = Steps(facts), Quorum = QuorumLine(facts), Refusals = Refusals(facts), Runner = facts.Runner,
            OffUnproven = facts.Off is { Unproven: true }, Targets = Targets(facts)
        };
    }

    /// <summary>
    ///     Objects that the removal changes, as the passkey names them: the node, its VMs and containers, their HA resource (moved or deleted), the
    ///     resources of a group left empty, the HA groups and rules that name the node, its OSDs, the storages and the replications of its configuration.
    /// </summary>
    public static IReadOnlyList<string> Targets(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var ha = facts.Ha ?? [];
        var emptied = ha.Where(e => !e.Rule && WithoutNode(e.Nodes, facts.Node) is null).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. new[] { PasskeyPlan.NodeTarget(facts.Node) }
                .Concat(facts.Guests.Select(g => PasskeyPlan.GuestTarget(g.Type, g.VmId)))
                .Concat(facts.Guests.Where(g => (facts.Online || g.Lost) && (g.HaManaged || facts.HaResources.Any(r => r.Sid == Sid(g)))).Select(g => "resources/" + Sid(g)))
                .Concat(facts.HaResources.Where(r => r.Group is { } group && emptied.Contains(group)).Select(r => "resources/" + r.Sid))
                .Concat(ha.Select(e => (e.Rule ? "rules/" : "groups/") + e.Name))
                .Concat(facts.Ceph.Osds.Order().Select(id => string.Create(CultureInfo.InvariantCulture, $"osd/{id}")))
                .Concat(StorageChanges(facts.Storages ?? [], facts.Node).Select(c => PasskeyPlan.StorageTarget(c.Storage)))
                .Concat(ReplicationsToDrop(facts.Replications ?? [], facts.Node, facts.Online).Select(r => "replication/" + r.Id))
                .Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>HA resource of a guest ("vm:104", "ct:201").</summary>
    public static string Sid(NodeRemovalGuest guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return string.Create(CultureInfo.InvariantCulture, $"{(guest.Type == GuestType.Lxc ? "ct" : "vm")}:{guest.VmId}");
    }

    /// <summary>The steps, in job order: HA, VMs, Ceph, config, shutdown (online node), delnode, leftovers.</summary>
    public static IReadOnlyList<NodeRemovalStepDto> Steps(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var steps = new List<NodeRemovalStepDto>();
        if (HaStep(facts) is { } ha)
            steps.Add(ha);
        steps.AddRange(GuestSteps(facts));
        if (CephStep(facts) is { } ceph)
            steps.Add(ceph);
        steps.Add(ConfigStep(facts));
        if (facts.Online)
            steps.Add(new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Shutdown, Label = F(Messages.NodeRemoval_Step_Shutdown, facts.Node) });
        steps.Add(facts.Runner is { } runner
            ? new NodeRemovalStepDto
            {
                Kind = NodeRemovalStepKind.Delnode, Label = DelnodeCommand(facts.Node), Detail = F(Messages.NodeRemoval_Step_Delnode_Detail, runner),
                // Said right above the name to type again: that is what the name confirms.
                Warning = facts.Off is { Unproven: true } ? F(Messages.NodeRemoval_Off_Unproven, facts.Node) : null
            }
            : new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Delnode, Label = DelnodeCommand(facts.Node), Warning = facts.RunnerProblem ?? Messages.NodeRemoval_NoRunner });
        steps.Add(new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Traces, Label = Messages.NodeRemoval_Step_Traces, Detail = TracesDetail(facts) });
        return steps;
    }

    /// <summary>Command run ("pvecm delnode pve-demo3").</summary>
    public static string DelnodeCommand(string node) => $"pvecm delnode {node}";

    private static NodeRemovalStepDto? HaStep(NodeRemovalFacts f)
    {
        if (f.Ha is null)
            return new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Ha, Label = Messages.NodeRemoval_Step_Ha, Warning = F(Messages.NodeRemoval_HaUnreadable, f.HaError) };
        if (f.Ha.Count == 0)
            return null;
        var parts = f.Ha.Select(e => F(WithoutNode(e.Nodes, f.Node) is null ? Messages.NodeRemoval_Ha_Deleted : Messages.NodeRemoval_Ha_Left,
            F(e.Rule ? Messages.N3_Ha_RuleLabel : Messages.N3_Ha_GroupLabel, e.Name), f.Node));
        return new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Ha, Label = Messages.NodeRemoval_Step_Ha, Detail = string.Join(Words.Semicolon, parts) };
    }

    private static IEnumerable<NodeRemovalStepDto> GuestSteps(NodeRemovalFacts f)
    {
        if (f.GuestsError is { } error)
        {
            yield return new NodeRemovalStepDto
            {
                Kind = NodeRemovalStepKind.RecoverGuests, Label = Messages.NodeRemoval_Step_Recover, Warning = F(Messages.NodeRemoval_GuestsUnreadable, f.Node, error)
            };
            yield break;
        }

        if (f.Guests.Count == 0)
            yield break;
        if (f.Online)
        {
            var moving = f.Guests.Where(g => g.Target is not null).ToList();
            var stuck = f.Guests.Where(g => g.Target is null).ToList();
            var detail = Names(moving.Select(g => $"{g.Display} → {g.Target}{MoveMode(g)}"));
            yield return new NodeRemovalStepDto
            {
                Kind = NodeRemovalStepKind.MoveGuests, Label = Messages.NodeRemoval_Step_Move, Detail = moving.Count > 0 ? detail : null, Note = Count(f.Guests.Count),
                Warning = stuck.Count > 0 ? F(Messages.NodeRemoval_Stuck, ObjectList.Block(stuck.Select(g => $"{g.Display} : {g.Problem ?? Messages.NodeRemoval_NoTarget}"))) : null
            };
            yield break;
        }

        var recovered = f.Guests.Where(g => g is { Lost: false, Copies.Count: 0 }).ToList();
        if (recovered.Count > 0)
        {
            yield return new NodeRemovalStepDto
            {
                Kind = NodeRemovalStepKind.RecoverGuests, Label = Messages.NodeRemoval_Step_Recover,
                Detail = Names(recovered.Select(g => $"{g.Display} → {g.Target ?? "?"}")) + " " + Messages.NodeRemoval_ConfigMoved, Note = Count(recovered.Count),
                Warning = recovered.Any(g => g.Target is null) ? Messages.NodeRemoval_NoOnlineTarget : null
            };
        }

        var lost = f.Guests.Where(g => g.Lost).ToList();
        if (lost.Count > 0)
        {
            yield return new NodeRemovalStepDto
            {
                Kind = NodeRemovalStepKind.DropLost, Label = Messages.NodeRemoval_Step_Lost, Note = Count(lost.Count),
                Detail = Messages.NodeRemoval_Lost_Detail,
                Warning = string.Join(", ", lost.Select(g => $"{g.Display} ({string.Join(", ", g.LocalStorages)})"))
            };
        }
    }

    /// <summary>"(live)": running VM; "(restart)": running container; nothing otherwise (stopped, template).</summary>
    private static string MoveMode(NodeRemovalGuest g) => (g.Running && !g.Template, g.Type) switch
    {
        (true, GuestType.Qemu) => " " + Messages.NodeRemoval_Live,
        (true, GuestType.Lxc) => " " + Messages.NodeRemoval_Restart,
        _ => ""
    };

    private static NodeRemovalStepDto? CephStep(NodeRemovalFacts f)
    {
        var ceph = f.Ceph;
        if (ceph.Error is { } error)
            return new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Ceph, Label = Messages.NodeRemoval_Step_Ceph, Warning = F(Messages.NodeRemoval_CephUnreadable, error) };
        if (!ceph.Present)
            return null;
        var parts = new List<string>();
        if (ceph.Osds.Count > 0)
            parts.Add(F(ceph.Osds.Count > 1 ? Messages.NodeRemoval_Ceph_Osds_Many : Messages.NodeRemoval_Ceph_Osds_One, ObjectList.Block(ceph.Osds.Order().Select(CephSetupRules.OsdName))));
        var daemons = Daemons(ceph);
        if (daemons.Count > 0)
        {
            var format = (f.Online, daemons.Count > 1) switch
            {
                (true, true) => Messages.NodeRemoval_Ceph_Daemons_Many,
                (true, false) => Messages.NodeRemoval_Ceph_Daemons_One,
                (false, true) => Messages.NodeRemoval_Ceph_DaemonsLater_Many,
                _ => Messages.NodeRemoval_Ceph_DaemonsLater_One
            };
            parts.Add(F(format, ObjectList.Block(daemons)));
        }
        return new NodeRemovalStepDto { Kind = NodeRemovalStepKind.Ceph, Label = Messages.NodeRemoval_Step_Ceph, Detail = ObjectList.Lines(parts) };
    }

    private static List<string> Daemons(NodeRemovalCeph ceph) =>
        [.. ceph.Monitor ? ["mon"] : Array.Empty<string>(), .. ceph.Manager ? ["mgr"] : Array.Empty<string>(), .. ceph.Mds ? ["mds"] : Array.Empty<string>()];

    private static NodeRemovalStepDto ConfigStep(NodeRemovalFacts f)
    {
        var parts = StorageChanges(f.Storages ?? [], f.Node)
            .Select(c => c.Remove ? F(Messages.NodeRemoval_Config_StorageRemoved, c.Storage) : F(Messages.NodeRemoval_Config_StorageLeft, c.Storage, f.Node))
            .Concat(ReplicationsToDrop(f.Replications ?? [], f.Node, f.Online).Select(r => F(Messages.NodeRemoval_Config_Replication, r.Id)))
            .ToList();
        // A failed reading is not "nothing to clean up": the job reads again and cleans up when it starts.
        var unreadable = new[]
        {
            f.Storages is null ? Messages.NodeRemoval_Config_StoragesUnreadable : null,
            f.Replications is null ? Messages.NodeRemoval_Config_ReplicationsUnreadable : null
        }.OfType<string>().ToList();
        return new NodeRemovalStepDto
        {
            Kind = NodeRemovalStepKind.Config, Label = Messages.NodeRemoval_Step_Config,
            Detail = parts.Count > 0 ? Names(parts, Words.Semicolon) : unreadable.Count > 0 ? null : Messages.NodeRemoval_Config_Nothing,
            Warning = unreadable.Count > 0 ? string.Join(Words.Semicolon, unreadable) : null
        };
    }

    private static string TracesDetail(NodeRemovalFacts f)
    {
        var parts = new List<string> { $"/etc/pve/nodes/{f.Node}", Messages.NodeRemoval_Traces_Key };
        if (f.Ceph.Installed)
            parts.Add(Messages.NodeRemoval_Traces_Crush);
        if (!f.Online && Daemons(f.Ceph) is { Count: > 0 } daemons)
            parts.Add(string.Join(", ", daemons));
        return string.Join(", ", parts);
    }

    /// <summary>The only refusals: last node, cluster without quorum, quorum lost without it, Ceph too small or unreadable, VMs unreadable, no node for the SSH commands.</summary>
    public static IReadOnlyList<string> Refusals(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var refusals = new List<string>();
        if (facts.Off is { } off && OffRefusal(facts.Node, off, confirmed: true) is { } running)
            refusals.Add(running);
        if (facts.PendingNetwork is { } network)
            refusals.Add(network);
        if (facts.ClusterNodes < 2)
            refusals.Add(Messages.NodeRemoval_LastNode);
        else if (QuorumRefusal(facts) is { } quorum)
            refusals.Add(quorum);

        if (facts.Ceph.Error is { } cephError)
            refusals.Add(F(Messages.NodeRemoval_CephUnreadable, cephError));
        else if (CephTooSmall(facts.Ceph, facts.Node) is { } small)
            refusals.Add(small);
        else if (CephDaemonsRefusal(facts.Ceph, facts.Node, facts.Online) is { } daemons)
            refusals.Add(daemons);
        if (facts.GuestsError is { } guestsError)
            refusals.Add(F(Messages.NodeRemoval_GuestsUnreadable, facts.Node, guestsError));
        refusals.AddRange(CopyRefusals(facts.Guests));
        if (facts.Runner is null)
            refusals.Add(facts.RunnerProblem ?? Messages.NodeRemoval_NoRunner);
        // Proxmox no longer runs a backup restricted to a removed node: its VMs would no longer be backed up, without any notice.
        if (facts.PinnedBackups is null)
            refusals.Add(Messages.NodeRemoval_BackupsUnreadable);
        else if (facts.PinnedBackups.Count > 0)
            refusals.Add(F(Messages.NodeRemoval_PinnedBackups, facts.Node, ObjectList.Block(facts.PinnedBackups)));
        if (facts.Passkey && Targets(facts).Count is var named and > PasskeyPlan.MaxTargets)
            refusals.Add(F(Messages.NodeRemoval_TooManyTargets, facts.Node, named, PasskeyPlan.MaxTargets));
        return refusals;
    }

    /// <summary>
    ///     Quorum absent, unreadable, or lost without the node; an online node is also stopped before it leaves: off, it stays expected in the quorum
    ///     until <c>pvecm delnode</c>, which needs the quorum. Judged at launch, then again just before the stop and before the removal. Null: kept.
    /// </summary>
    public static string? QuorumRefusal(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Quorate != true)
            return Messages.NodeRemoval_NoQuorum;
        if (VotesAfter(facts) is not { } after)
            return Messages.NodeRemoval_QDeviceUnknown;
        if (!Keeps(after))
            return F(Messages.NodeRemoval_QuorumLost, facts.Node, Votes(after));
        var stopped = (after.Present, after.Expected + VotesOf(facts).Node);
        return !facts.Online || Keeps(stopped)
            ? null
            : F(facts.ClusterNodes == 2 ? Messages.NodeRemoval_StopTwoNodes : Messages.NodeRemoval_StopQuorumLost, facts.Node, Votes(stopped));
    }

    private static NodeRemovalVotes VotesOf(NodeRemovalFacts facts) => facts.Votes ?? new NodeRemovalVotes(1, Math.Max(0, facts.ClusterNodes - 1), facts.OnlineOthers);

    /// <summary>VMs of a dead node whose disks have a copy elsewhere: where it is and what to do, one line per copy.</summary>
    public static IEnumerable<string> CopyRefusals(IEnumerable<NodeRemovalGuest> guests) =>
        guests.SelectMany(g => g.Copies.Select(c => Words.Labeled(g.Name.Length > 0 ? $"{g.Name} ({g.VmId})" : g.Display, MoveTexts.Sentence(c))));

    /// <summary>
    ///     Refusal of an offline node that still answers (its VMs may run there: started elsewhere, they would write twice to the same disks), or
    ///     whose power-off nothing proves without the request having <paramref name="confirmed" /> it; null: it may be removed.
    /// </summary>
    public static string? OffRefusal(string node, NodeOffReading off, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(off);
        if (off.Answers.Count > 0)
            return F(Messages.NodeRemoval_Off_Answers, node, ObjectList.Block(off.Answers));
        return off.Unproven && !confirmed ? F(Messages.NodeRemoval_Off_Unconfirmed, node) : null;
    }

    /// <summary>"Quorum without pve-demo3: 2 votes out of 2, kept."; null if the QDevice is unreadable or if no node remains.</summary>
    public static string? QuorumLine(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.ClusterNodes < 2 || VotesAfter(facts) is not { } votes)
            return null;
        return F(Keeps(votes) ? Messages.NodeRemoval_Quorum_Kept : Messages.NodeRemoval_Quorum_Lost, facts.Node, Votes(votes));
    }

    private static bool Keeps((int Present, int Expected) votes) => QuorumMajority.Holds(votes.Present, votes.Expected);

    private static string Votes((int Present, int Expected) votes) =>
        F(Words.Of(votes.Present, Messages.NodeRemoval_Votes_One, Messages.NodeRemoval_Votes_Many), votes.Present, votes.Expected);

    /// <summary>
    ///     Votes present and expected once the node is removed: the other nodes and the QDevice if configured (its vote
    ///     present if it answers); null if the QDevice could not be read.
    /// </summary>
    public static (int Present, int Expected)? VotesAfter(NodeRemovalFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var (_, others, online) = VotesOf(facts);
        return facts.QDevice switch
        {
            QDeviceState.Unknown => null,
            QDeviceState.Absent => (online, others),
            QDeviceState.Connected => (online + 1, others + 1),
            _ => (online, others + 1)
        };
    }

    /// <summary>
    ///     Refusal to remove the node's Ceph daemons (null: allowed): its monitor would leave less than half of the monmap in quorum (or
    ///     no monitor), its manager is the only one, or its active MDS has no other MDS in service to take over the CephFS.
    /// </summary>
    public static string? CephDaemonsRefusal(NodeRemovalCeph ceph, string node, bool online)
    {
        ArgumentNullException.ThrowIfNull(ceph);
        if (!ceph.Installed)
            return null;
        if (ceph.Monitor)
        {
            // Monmap without this monitor: more than half must stay in quorum (3 with one stopped, removing one of the other two: 1 of 2, no).
            var after = ceph.Monitors - 1;
            var quorumAfter = ceph.MonitorsInQuorum - (ceph.MonitorInQuorum ? 1 : 0);
            if (after <= 0)
                return F(Messages.NodeRemoval_CephLastMonitor, node);
            if (!QuorumMajority.Holds(quorumAfter, after))
                return F(Messages.NodeRemoval_CephMonQuorum, node, quorumAfter, after);
        }

        // Dead node: its manager and MDS are already lost, the removal takes away nothing more.
        if (!online)
            return null;
        if (ceph.Manager && ceph.ManagersAfter == 0)
            return F(Messages.NodeRemoval_CephLastManager, node);
        return ceph.MdsActive && ceph.MdsUpAfter == 0 ? F(Messages.NodeRemoval_CephLastMds, node) : null;
    }

    /// <summary>
    ///     Ceph too small without the node: fewer OSD-carrying nodes, or fewer OSDs, than copies of the largest pool (one copy per node,
    ///     default rule), or last node of its site while a pool spreads its copies across the sites (the copy of that site would have
    ///     nowhere left to go); null if there is still enough room for the copies (or if there is no Ceph, or nothing of Ceph on the
    ///     node).
    /// </summary>
    public static string? CephTooSmall(NodeRemovalCeph ceph, string node)
    {
        ArgumentNullException.ThrowIfNull(ceph);
        if (!ceph.Installed || ceph.Osds.Count == 0 || ceph.MaxPoolSize <= 0)
            return null;
        if (ceph.HostsAfter < ceph.MaxPoolSize)
            return F(Messages.NodeRemoval_CephTooFewHosts, node, ceph.HostsAfter, ceph.MaxPoolSize, ceph.BiggestPool);
        if (ceph is { Site: { } site, SitesRule: true, SiteHostsAfter: 0 })
            return F(Messages.NodeRemoval_CephLastOfSite, node, site);
        return ceph.OsdsAfter < ceph.MaxPoolSize ? F(Messages.NodeRemoval_CephTooFewOsds, node, ceph.OsdsAfter, ceph.MaxPoolSize, ceph.BiggestPool) : null;
    }

    /// <summary>
    ///     Node list of an HA group or rule ("pve1:2,pve3:1") without <paramref name="node" />, priorities kept; null if nobody is left
    ///     (group or rule to delete).
    /// </summary>
    public static string? WithoutNode(string? nodes, string node)
    {
        var left = Entries(nodes).Where(e => !string.Equals(e.Split(':')[0], node, StringComparison.Ordinal)).ToList();
        return left.Count == 0 ? null : string.Join(',', left);
    }

    /// <summary>The list ("pve1:2,pve3") names the node.</summary>
    public static bool Cites(string? nodes, string node) => Entries(nodes).Any(e => string.Equals(e.Split(':')[0], node, StringComparison.Ordinal));

    private static string[] Entries(string? nodes) =>
        (nodes ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>storage.cfg without the node: storage removed if it was only on it, otherwise its nodes= list without it; those that do not name it are ignored.</summary>
    public static IReadOnlyList<NodeRemovalStorageChange> StorageChanges(IEnumerable<NodeRemovalStorage> storages, string node)
    {
        ArgumentNullException.ThrowIfNull(storages);
        return storages.Where(s => !string.IsNullOrWhiteSpace(s.Nodes) && Cites(s.Nodes, node))
            .Select(s => WithoutNode(s.Nodes, node) is { } rest ? new NodeRemovalStorageChange(s.Storage, false, rest) : new NodeRemovalStorageChange(s.Storage, true, null))
            .OrderBy(c => c.Storage, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    ///     Replication jobs to delete: those toward the node; for a dead node, also those starting from it (its VM changes node through
    ///     the configuration, without a migration that would carry the job along).
    /// </summary>
    public static IReadOnlyList<NodeRemovalReplication> ReplicationsToDrop(IEnumerable<NodeRemovalReplication> jobs, string node, bool online)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.Where(j => j.Target == node || (!online && j.Source == node)).OrderBy(j => j.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Destination node of each VM of a dead node (configuration moved): the online node with the most free memory, recomputed after
    ///     each placed VM (its memory reserved). No online node: no target.
    /// </summary>
    public static IReadOnlyDictionary<int, string> RecoverTargets(IEnumerable<(int VmId, long Memory)> guests, IEnumerable<(string Name, long Free)> onlineNodes)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(onlineNodes);
        var free = onlineNodes.ToDictionary(n => n.Name, n => n.Free, StringComparer.Ordinal);
        var targets = new Dictionary<int, string>();
        if (free.Count == 0)
            return targets;
        foreach (var (vmId, memory) in guests.OrderByDescending(g => g.Memory).ThenBy(g => g.VmId))
        {
            var best = free.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key;
            targets[vmId] = best;
            free[best] -= memory;
        }

        return targets;
    }

    /// <summary>
    ///     Output of the script's "guest-confs": for each VM or container of the dead node, "conf=qemu 101" (or lxc), its "key: value"
    ///     lines (main section), then "conf-end". Output that does not follow this format is ignored line by line.
    /// </summary>
    public static IReadOnlyList<(int VmId, GuestType Type, IReadOnlyDictionary<string, string> Config)> ParseGuestConfs(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var result = new List<(int, GuestType, IReadOnlyDictionary<string, string>)>();
        (int VmId, GuestType Type, Dictionary<string, string> Config)? current = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("conf=", StringComparison.Ordinal))
            {
                current = line[5..].Split(' ', 2) is [var kind and ("qemu" or "lxc"), var id] && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                    ? (vmId, kind == "lxc" ? GuestType.Lxc : GuestType.Qemu, new Dictionary<string, string>(StringComparer.Ordinal))
                    : null;
                continue;
            }

            if (current is not { } open)
                continue;
            if (line == "conf-end")
            {
                result.Add((open.VmId, open.Type, open.Config));
                current = null;
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && !line.StartsWith('#'))
                open.Config[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        return result;
    }

    /// <summary>
    ///     Node that will run the SSH commands ("pvecm delnode"…): online, other than the removed one, reached with the maintenance SSH
    ///     key; first those whose script already knows all the removal commands, then those that can update themselves, by name.
    ///     Otherwise null and the reason.
    /// </summary>
    /// <param name="node">Node to remove.</param>
    /// <param name="nodes">Cluster nodes and their state.</param>
    /// <param name="hasKey">The maintenance SSH key exists.</param>
    /// <param name="joined">Nodes reached with the key and the version of their script (null: not read yet).</param>
    public static (string? Runner, string? Problem) ChooseRunner(string node, IReadOnlyList<(string Name, bool Online)> nodes, bool hasKey,
        IReadOnlyDictionary<string, int?> joined)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(joined);
        if (!hasKey)
            return (null, Messages.NodeRemoval_NoKey);
        var candidates = nodes.Where(n => n.Online && !string.Equals(n.Name, node, StringComparison.Ordinal) && joined.ContainsKey(n.Name))
            .Select(n => (n.Name, Version: joined[n.Name]))
            .ToList();
        if (candidates.Count == 0)
            return (null, Messages.NodeRemoval_NoRunner);
        var usable = candidates.Where(c => NodeSshRules.ScriptState(c.Version) != NodeSshScriptState.Reinstall)
            .OrderBy(c => c.Version >= NodeSshRules.MinVersion(NodeSshCommand.NodeForget) ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        return usable.Count > 0
            ? (usable[0].Name, null)
            : (null, F(Messages.NodeRemoval_RunnerTooOld, ObjectList.Block(candidates.Select(c => c.Name).Order(StringComparer.Ordinal))));
    }

    /// <summary>
    ///     Operation in progress on the datacenter that prevents removing a node: a Ceph operation (<see cref="CephSetupRules.TouchesCeph" />)
    ///     or one on all nodes (<see cref="ClusterNodeOpsRules.Conflicts" />: adding or removing a node, maintenance, certificates,
    ///     script), which themselves refuse to start during a removal, or a VM move (evacuation, return, rebalancing, bulk migration)
    ///     that could target the node; null otherwise.
    /// </summary>
    public static JobDto? RunningConflict(IEnumerable<JobDto> jobs, string datacenterId) =>
        jobs.FirstOrDefault(j => j.DatacenterId == datacenterId && !j.IsFinished
                                 && (ClusterNodeOpsRules.Conflicts(j.Tool) || CephSetupRules.TouchesCeph(j.Tool) || MassGestureRules.MovesGuests(j.Tool)));

    /// <summary>Node name retyped (common rule <see cref="ConfirmNameRules" />).</summary>
    public static bool IsConfirmed(string? typed, string node) => ConfirmNameRules.Matches(typed, node);

    /// <summary>Message of a refusal: "Removal of pve-demo3 refused: …".</summary>
    public static string Refused(string node, IEnumerable<string> refusals) => F(Messages.NodeRemoval_Refused, node, string.Join(Words.Semicolon, refusals));

    private static string Count(int count) => F(Messages.NodeRemoval_Count, count);

    /// <summary>At most <see cref="MaxNames" /> items, then "…".</summary>
    private static string Names(IEnumerable<string> items, string separator = ", ")
    {
        var list = items.ToList();
        return string.Join(separator, list.Take(MaxNames)) + (list.Count > MaxNames ? "…" : "");
    }
}
