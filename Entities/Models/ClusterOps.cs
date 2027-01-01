namespace Entities.Models;

/// <summary>VM or container of the full shutdown: running before the shutdown, started again at restart (Proxmox start order).</summary>
public sealed record ClusterPowerGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Node { get; init; } = "";

    /// <summary>Proxmox start order ("startup: order=N"), null: no order (started after the others, stopped before).</summary>
    public int? Order { get; init; }

    /// <summary>Pause after its start before the next group ("startup: up=S"); null: none.</summary>
    public int? Up { get; init; }

    /// <summary>Machine as it was at the shutdown (stable markers), kept for the restart; never sent to the interface.</summary>
    public GuestIdentity? Identity { get; init; }
}

/// <summary>Node of the full shutdown, in shutdown order (the one the application goes through comes last).</summary>
public sealed record ClusterPowerNodeDto
{
    public required string Name { get; init; }
    public bool Online { get; init; }

    /// <summary>The application talks to Proxmox through this node: powered off last.</summary>
    public bool Entry { get; init; }
}

/// <summary>
///     Ordered full shutdown of the cluster (power cut) and restart: what will be stopped, or what was stopped by the application (VMs kept
///     for the restart).
/// </summary>
public sealed record ClusterPowerDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>The cluster responds (read just now); no: nodes and VMs unknown (everything may be powered off).</summary>
    public bool Reachable { get; init; }

    /// <summary>Nodes in shutdown order (the entry node last).</summary>
    public IReadOnlyList<ClusterPowerNodeDto> Nodes { get; init; } = [];

    /// <summary>Shutdown: running VMs, in stop order; restart: VMs kept, in start order.</summary>
    public IReadOnlyList<ClusterPowerGuestDto> Guests { get; init; } = [];

    public bool CephPresent { get; init; }

    /// <summary>Stopped by the application, waiting for "Restart": date, author, Ceph flags set.</summary>
    public DateTimeOffset? StoppedAt { get; init; }

    public string? StoppedBy { get; init; }
    public IReadOnlyList<string> CephFlags { get; init; } = [];

    /// <summary>The shutdown will disarm HA before powering off (PVE 9.1+, HA resources present; no. 30).</summary>
    public bool HaDisarm { get; init; }

    /// <summary>HA disarmed by the shutdown: bringing the cluster back up (or forgetting the shutdown) arms it again.</summary>
    public bool HaDisarmed { get; init; }

    /// <summary>Shutdown interrupted or failed: it can be resumed ("Stop everything"), forgotten, or the cluster brought back up.</summary>
    public bool Interrupted { get; init; }

    /// <summary>Cluster back up, but some VMs of the shutdown are not (missing node, start refused): <see cref="Guests" /> holds only those.</summary>
    public bool Remaining { get; init; }

    /// <summary>Node the application goes through recognized; no: the last node of the list is powered off last anyway.</summary>
    public bool EntryKnown { get; init; } = true;

    /// <summary>Reason that prevents the shutdown; null: possible.</summary>
    public string? ShutdownBlocked { get; init; }

    /// <summary>Reason that prevents the restart; null: possible.</summary>
    public string? StartBlocked { get; init; }

    /// <summary>Shutdown or restart in progress (link to its job).</summary>
    public string? ActiveJobId { get; init; }
}

/// <summary>Adding a node to the cluster: the new node (name, address) and the root password of the cluster (for the launch only).</summary>
public sealed record NodeJoinRequest
{
    /// <summary>Host name of the new node (checked with the SSH key).</summary>
    public string Name { get; init; } = "";

    /// <summary>IPv4 address of the new node: SSH and first Corosync link.</summary>
    public string Address { get; init; } = "";

    /// <summary>Address of the second Corosync link, if the cluster has two.</summary>
    public string? Link1 { get; init; }

    /// <summary>Root password of a cluster node (pvecm add): never kept, never written to a log or the audit.</summary>
    public string? Password { get; init; }

    /// <summary>SSH fingerprint of the new node that the person compared (<see cref="NodeJoinPreviewDto.HostKey" />): without it, the password does not leave.</summary>
    public string? HostKey { get; init; }

    /// <summary>The password never appears (logs, exceptions).</summary>
    public override string ToString() => $"NodeJoinRequest {{ Name = {Name}, Address = {Address}, Link1 = {Link1}, Password = ***, HostKey = {HostKey} }}";
}

/// <summary>Preview of adding a node: checks (SSH key, name, version, VMs, quorum, Corosync network) and what prevents launching.</summary>
public sealed record NodeJoinPreviewDto
{
    public required DatacenterRef Datacenter { get; init; }
    public string? ClusterName { get; init; }

    /// <summary>Corosync links of the cluster (a second link requires the address <see cref="NodeJoinRequest.Link1" />).</summary>
    public int Links { get; init; } = 1;

    /// <summary>Cluster node through which the new node joins ("pvecm add &lt;address&gt;").</summary>
    public string? Member { get; init; }

    public IReadOnlyList<MaintenanceCheckDto> Checks { get; init; } = [];

    /// <summary>First blocking check; null: possible.</summary>
    public string? Blocked { get; init; }

    /// <summary>Command that installs the SSH key, to paste on the new node when it is not there.</summary>
    public string? InstallCommand { get; init; }

    /// <summary>Proxmox VE version of the new node, read with the SSH key ("9.0.11"); null: not read.</summary>
    public string? Version { get; init; }

    /// <summary>Addition already in progress on this datacenter.</summary>
    public string? ActiveJobId { get; init; }

    /// <summary>SSH fingerprint kept for the new node, to be compared before the addition; null: the node was not read.</summary>
    public string? HostKey { get; init; }
}
