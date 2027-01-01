using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Outcome of a check of the new host: good, to fix (through the SSH key), or handled by a later step.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeCheckState>))]
public enum NodeCheckState
{
    Ok,
    Fix,
    Later
}

/// <summary>A check of the new host (Checks step of "Add a node").</summary>
public sealed record NodeCheckDto
{
    /// <summary>versions, repos, clock, dns, nics, mtu, corosync, pbs, tfa.</summary>
    public required string Code { get; init; }

    public required string Label { get; init; }
    public NodeCheckState State { get; init; }
    public required string Message { get; init; }

    /// <summary>What "Fix" changes, shown before doing it; null: nothing to fix through the key.</summary>
    public string? Change { get; init; }

    /// <summary>"Fix" reboots the host (card names): the wizard waits for its return.</summary>
    public bool Reboots { get; init; }

    /// <summary>Long fix (package update): a job, tracked in the banner.</summary>
    public bool Job { get; init; }
}

/// <summary>Checks of the new host: read through the SSH key, compared with the other hosts (read through the API).</summary>
public sealed record NodeChecksDto
{
    public required DatacenterRef Datacenter { get; init; }
    public required string Node { get; init; }

    /// <summary>Cluster host taken as a model (network, NTP, firewall).</summary>
    public string? Member { get; init; }

    public IReadOnlyList<NodeCheckDto> Checks { get; init; } = [];

    /// <summary>The host cannot be read (SSH key, script): the reason, and nothing else.</summary>
    public string? Error { get; init; }
}

/// <summary>"Fix" a check: the new host and the code of the check (the fix is recomputed by the API).</summary>
public sealed record NodeFixRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public string? Link1 { get; init; }
    public string Code { get; init; } = "";
}

/// <summary>Outcome of a fix: the checks read again, or the job started (update), or the host rebooting.</summary>
public sealed record NodeFixResultDto
{
    public NodeChecksDto? Checks { get; init; }
    public JobDto? Job { get; init; }
    public bool Rebooting { get; init; }

    /// <summary>Host rebooting: minutes allowed for its return (node return delay setting) before we stop waiting.</summary>
    public int RebootWaitMinutes { get; init; }

    public string Message { get; init; } = "";
}

/// <summary>Bond of the new host: LACP (802.3ad) or active/passive.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeBondMode>))]
public enum NodeBondMode
{
    Lacp,
    ActiveBackup
}

/// <summary>Network step: the new host and the choices (bond, VLANs, jumbo); null: those of the model host.</summary>
public sealed record NodeNetworkRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public string? Link1 { get; init; }
    public NodeBondMode? Mode { get; init; }

    /// <summary>VLAN interfaces retained ("vmbr0.30"); null: all those of the model host.</summary>
    public IReadOnlyList<string>? Vlans { get; init; }

    public bool? Jumbo { get; init; }
}

/// <summary>VLAN of the model host, copied to the new host with its address (same address ending as the new host).</summary>
public sealed record NodeVlanDto
{
    public required string Iface { get; init; }
    public int Id { get; init; }
    public required string Label { get; init; }
    public string? Cidr { get; init; }
    public bool Selected { get; init; }
}

/// <summary>Network proposed for the new host, copied from the model host: bond, VLANs, jumbo, and what changes.</summary>
public sealed record NodeNetworkPlanDto
{
    public string? Member { get; init; }
    public string? Bond { get; init; }
    public IReadOnlyList<string> Slaves { get; init; } = [];
    public NodeBondMode Mode { get; init; }
    public IReadOnlyList<NodeVlanDto> Vlans { get; init; } = [];

    /// <summary>MTU of the model host's jumbo frames; 0: it has none.</summary>
    public int JumboMtu { get; init; }

    public bool Jumbo { get; init; }

    /// <summary>What the application changes, one line per interface; empty: the network is already that of the model host.</summary>
    public IReadOnlyList<string> Changes { get; init; } = [];

    /// <summary>What prevents applying; null: possible.</summary>
    public string? Blocked { get; init; }

    /// <summary>Delay of the automatic rollback ("hotes.nouveau.reseau.retour" setting).</summary>
    public int RevertSeconds { get; init; }

    /// <summary>Cluster host to which iperf3 measures the throughput.</summary>
    public string? IperfTarget { get; init; }
}

/// <summary>Network applied: time of the automatic rollback, host reached through its new configuration.</summary>
public sealed record NodeNetworkApplyDto
{
    public DateTimeOffset RevertAt { get; init; }
    public int Seconds { get; init; }

    /// <summary>The SSH key still reaches the host: "Keep" is possible.</summary>
    public bool Reachable { get; init; }

    public string? Message { get; init; }
}

/// <summary>Throughput measured by iperf3 from the new host to a cluster host.</summary>
public sealed record NodeIperfDto
{
    public required string Member { get; init; }
    public double Gbits { get; init; }
}

/// <summary>Cluster step: what is already done and what remains, read from the cluster.</summary>
public sealed record NodeClusterStateDto
{
    public required DatacenterRef Datacenter { get; init; }
    public required string Node { get; init; }
    public bool Joined { get; init; }
    public string? Member { get; init; }

    /// <summary>Ceph on the cluster; free SSD and NVMe disks of the new host, OSDs it carries, Ceph to be installed on it.</summary>
    public bool Ceph { get; init; }

    public bool CephInstall { get; init; }
    public IReadOnlyList<CephFreeDiskDto> Disks { get; init; } = [];
    public IReadOnlyList<int> Osds { get; init; } = [];

    /// <summary>CRUSH site and zone of the model host (null: outside a site); site of the new host once its OSDs are created.</summary>
    public string? CephSite { get; init; }

    public string? CephZone { get; init; }
    public string? NodeCephSite { get; init; }

    /// <summary>PBS storages restricted to certain nodes, without the new one; all the PBS storages.</summary>
    public IReadOnlyList<string> PbsMissing { get; init; } = [];

    public IReadOnlyList<string> Pbs { get; init; } = [];

    /// <summary>Firewall rules of the model host, and those of the new host.</summary>
    public int FirewallRules { get; init; }

    public int NodeFirewallRules { get; init; }

    /// <summary>root@pam has a TOTP; null: unreadable.</summary>
    public bool? RootTotp { get; init; }

    /// <summary>The person may set or remove the second factor of root (infra administrator).</summary>
    public bool TotpAllowed { get; init; } = true;

    /// <summary>Running VMs offered for the HA test (migrated to the new host, then back).</summary>
    public IReadOnlyList<NodeHaCandidateDto> HaCandidates { get; init; } = [];

    /// <summary>@pam accounts of the cluster (a Linux account on each host), Prometheus exporter and governor of the model host.</summary>
    public IReadOnlyList<string> PamUsers { get; init; } = [];

    public bool Exporter { get; init; }
    public string? Governor { get; init; }
}

/// <summary>VM offered for the HA test.</summary>
public sealed record NodeHaCandidateDto(int VmId, string Name, string Node);

/// <summary>An action of the Cluster step on the new host (PBS storages, firewall, what the SSH key installs).</summary>
public sealed record NodeStepRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
}

/// <summary>PBS storages opened to the new host (for "Undo").</summary>
public sealed record NodePbsResultDto
{
    public IReadOnlyList<string> Storages { get; init; } = [];
}

/// <summary>"Undo" the PBS storages opened to the new host.</summary>
public sealed record NodePbsUndoRequest
{
    public string Name { get; init; } = "";
    public IReadOnlyList<string> Storages { get; init; } = [];
}

/// <summary>Firewall of the new host copied from the model host: rules added, previous state (for "Undo").</summary>
public sealed record NodeFirewallResultDto
{
    public int Rules { get; init; }

    /// <summary>The rules added, one line each, from the top: "Undo" removes them only if they are still the first ones.</summary>
    public IReadOnlyList<string> Copied { get; init; } = [];

    public bool WasEnabled { get; init; }

    /// <summary>Options copied and their previous value on the host (null: absent), restored by "Undo".</summary>
    public IReadOnlyDictionary<string, string?> Previous { get; init; } = new Dictionary<string, string?>();
}

/// <summary>"Undo" the copied firewall: rules added (at the top) and previous state.</summary>
public sealed record NodeFirewallUndoRequest
{
    public string Name { get; init; } = "";
    public int Rules { get; init; }

    /// <summary>The rules added, as given by the copy (<see cref="NodeFirewallResultDto.Copied" />).</summary>
    public IReadOnlyList<string> Copied { get; init; } = [];

    public bool WasEnabled { get; init; }

    /// <summary>Options copied and their previous value (<see cref="NodeFirewallResultDto.Previous" />).</summary>
    public IReadOnlyDictionary<string, string?> Previous { get; init; } = new Dictionary<string, string?>();
}

/// <summary>
///     TOTP of root@pam: otpauth:// address (shown once as a QR code, never kept by the application) and the code read on the phone, which
///     confirms it.
/// </summary>
public sealed record NodeTotpRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public string Uri { get; init; } = "";
    public string Code { get; init; } = "";

    /// <summary>The address (the secret) never appears (logs, exceptions).</summary>
    public override string ToString() => $"NodeTotpRequest {{ Name = {Name}, Address = {Address}, Uri = ***, Code = *** }}";
}

/// <summary>TOTP set (for "Undo").</summary>
public sealed record NodeTotpResultDto
{
    public required string Id { get; init; }
}

/// <summary>"Undo" the TOTP that was set.</summary>
public sealed record NodeTotpUndoRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public string Id { get; init; } = "";
}

/// <summary>What the SSH key installed (accounts, Prometheus exporter, governor), for "Undo".</summary>
public sealed record NodeHostExtrasDto
{
    /// <summary>NTP active (set up here if it was still missing: a fix, which "Undo" does not revert).</summary>
    public bool Ntp { get; init; }

    public IReadOnlyList<string> Accounts { get; init; } = [];
    public bool Exporter { get; init; }
    public string? Governor { get; init; }

    /// <summary>Previous governor (restored by "Undo").</summary>
    public string? GovernorBefore { get; init; }
}

/// <summary>"Undo" what the SSH key installed.</summary>
public sealed record NodeHostExtrasUndoRequest
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public IReadOnlyList<string> Accounts { get; init; } = [];
    public bool Exporter { get; init; }
    public string? GovernorBefore { get; init; }
}

/// <summary>HA test: a running VM migrated to the new host, then back.</summary>
public sealed record NodeHaTestRequest
{
    public string Name { get; init; } = "";
    public int VmId { get; init; }
}
