namespace Entities.Models;

/// <summary>Step of a node removal (Tools › Remove a node page), in the order in which the job carries them out.</summary>
public enum NodeRemovalStepKind
{
    /// <summary>The node leaves the HA groups (PVE 8) and the node affinity rules (PVE 9).</summary>
    Ha,

    /// <summary>Online node: each VM and container migrated to another online node.</summary>
    MoveGuests,

    /// <summary>Dead node: the configuration of the VMs on shared storage moved to an online node.</summary>
    RecoverGuests,

    /// <summary>Dead node: VMs on a local disk, lost, their configuration deleted.</summary>
    DropLost,

    /// <summary>OSDs marked out, rebalancing awaited, OSDs stopped and purged; monitor, manager and MDS removed.</summary>
    Ceph,

    /// <summary>storage.cfg (nodes=) and replication jobs to or from the node.</summary>
    Config,

    /// <summary>Online node: shut down, then awaited until unreachable.</summary>
    Shutdown,

    /// <summary>pvecm delnode from another node, through the maintenance SSH key.</summary>
    Delnode,

    /// <summary>/etc/pve/nodes/&lt;nœud&gt;, its known SSH key, its CRUSH bucket.</summary>
    Traces
}

/// <summary>A row of "What the script does, in order": label, detail computed for the node, note on the right, alert.</summary>
public sealed record NodeRemovalStepDto
{
    public NodeRemovalStepKind Kind { get; init; }
    public required string Label { get; init; }
    public string? Detail { get; init; }

    /// <summary>On the right ("2 VMs").</summary>
    public string? Note { get; init; }

    /// <summary>What will make the step fail (VM without a node to host it) or what will be lost (VM on a local disk of a dead node).</summary>
    public string? Warning { get; init; }
}

/// <summary>Card of a node in choice 1: state, VMs and containers, OSDs, monitor.</summary>
public sealed record NodeRemovalNodeDto
{
    public required string Name { get; init; }
    public bool Online { get; init; }

    /// <summary>VMs and containers, excluding templates (the same count as the node page and the node list).</summary>
    public int Guests { get; init; }

    /// <summary>Templates of the node (taken over or to be placed elsewhere on removal, never counted in <see cref="Guests" />).</summary>
    public int Templates { get; init; }

    public int Osds { get; init; }
    public bool Monitor { get; init; }

    /// <summary>"offline for 14 min" (process memory), null: online or unknown.</summary>
    public string? OfflineNote { get; init; }
}

/// <summary>Removal plan of a node: steps, quorum without it, refusals, node that will run the SSH commands, job in progress.</summary>
public sealed record NodeRemovalPlanDto
{
    public required string Node { get; init; }
    public bool Online { get; init; }
    public IReadOnlyList<NodeRemovalStepDto> Steps { get; init; } = [];

    /// <summary>Objects that the removal changes, as a passkey names them ("nodes/pve3", "qemu/104", "osd/5").</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>"Quorum without pve-demo3: 2 votes out of 2, kept."</summary>
    public string? Quorum { get; init; }

    /// <summary>The only refusals: quorum lost without this node, Ceph too small without its OSDs (and what prevents knowing or acting).</summary>
    public IReadOnlyList<string> Refusals { get; init; } = [];

    /// <summary>Online node, reached through the maintenance SSH key, that will run "pvecm delnode"; null: none (the reason is a refusal).</summary>
    public string? Runner { get; init; }

    /// <summary>Offline node whose power-off could not be checked from here: typing its name confirms it (<see cref="NodeRemovalRequest.PoweredOff" />).</summary>
    public bool OffUnproven { get; init; }

    /// <summary>Operation in progress on the datacenter that prevents acting (maintenance, Ceph, another removal).</summary>
    public string? RunningJobId { get; init; }

    public string? RunningJobTitle { get; init; }

    /// <summary>No refusal, nothing in progress: the button lights up (name typed and arming also required).</summary>
    public bool Ready => Refusals.Count == 0 && RunningJobId is null;
}

/// <summary>"Remove a node" page: the nodes of the datacenter and, once a node is chosen, its plan.</summary>
public sealed record NodeRemovalPageDto
{
    public IReadOnlyList<NodeRemovalNodeDto> Nodes { get; init; } = [];
    public NodeRemovalPlanDto? Plan { get; init; }
}

/// <summary>Removal request: the name of the node as typed (the API compares it itself).</summary>
public sealed record NodeRemovalRequest
{
    public string Confirm { get; init; } = "";

    /// <summary>
    ///     The plan shown said that nothing proves the node is powered off (<see cref="NodeRemovalPlanDto.OffUnproven" />): the typed name confirms
    ///     it. Not sent while nothing proves it: refused.
    /// </summary>
    public bool PoweredOff { get; init; }
}
