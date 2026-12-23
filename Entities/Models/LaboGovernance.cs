namespace Entities.Models;

// Lab: access to templates, extensions and requests to the administrators, VMs of the pool, capacity safeguards.

// ============================================================================================ Access to templates

/// <summary>To whom a template access row is given.</summary>
public enum LaboPrincipalType
{
    /// <summary>A person (local account or Entra ID identity).</summary>
    User,

    /// <summary>A group from the Rights page (including one linked to an Entra ID group).</summary>
    Group,

    /// <summary>Everyone (who has the lab).</summary>
    Everyone
}

/// <summary>"template → who" row: the person, the group or everyone sees this template in the lab.</summary>
public sealed record LaboTemplateAccessDto
{
    public long Id { get; init; }
    public int TemplateVmId { get; init; }
    public string TemplateName { get; init; } = "";
    public LaboPrincipalType PrincipalType { get; init; }

    /// <summary>Person: login identifier ("user:…" for a local account); group: its identifier; everyone: empty.</summary>
    public string PrincipalId { get; init; } = "";

    public string Label { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
}

public sealed record LaboTemplateAccessRequest
{
    public int TemplateVmId { get; init; }
    public LaboPrincipalType PrincipalType { get; init; }
    public string PrincipalId { get; init; } = "";
}

/// <summary>Person or group offered in the add row.</summary>
public sealed record LaboPrincipalOption
{
    public required string Id { get; init; }
    public required string Label { get; init; }

    /// <summary>Details shown (identifier, "Entra ID group", "known identity").</summary>
    public string? Detail { get; init; }
}

/// <summary>"Template access" page: all the templates of the lab datacenter, the rows, and who can be chosen.</summary>
public sealed record LaboTemplateAccessPageDto
{
    public bool Configured { get; init; }
    public DatacenterRef? Datacenter { get; init; }

    /// <summary>False if the inventory of the lab datacenter could not be read (Proxmox stopped or slow): no template is then declared absent from it.</summary>
    public bool Reachable { get; init; } = true;

    /// <summary>All the templates of the lab datacenter (VMID, name, node, OS, RAM, cloudbase-init).</summary>
    public IReadOnlyList<LaboTemplateDto> Templates { get; init; } = [];

    public IReadOnlyList<LaboTemplateAccessDto> Lines { get; init; } = [];
    public IReadOnlyList<LaboPrincipalOption> People { get; init; } = [];
    public IReadOnlyList<LaboPrincipalOption> Groups { get; init; } = [];

    /// <summary>Environment models, to tell which ones use a template.</summary>
    public IReadOnlyList<LaboModelDto> Models { get; init; } = [];
}

// ============================================================================================ Prolongations

public enum LaboExtensionState
{
    Pending,
    Granted,
    Refused
}

/// <summary>Extension request addressed to the administrators, once the self-service extensions are used up.</summary>
public sealed record LaboExtensionRequestDto
{
    public long Id { get; init; }
    public string EnvironmentId { get; init; } = "";
    public string EnvironmentName { get; init; } = "";
    public string RequesterId { get; init; } = "";
    public string RequesterName { get; init; } = "";

    /// <summary>The requester has an email address: the answer is sent to them by email, otherwise only to their bell.</summary>
    public bool RequesterHasMail { get; init; } = true;

    public string Reason { get; init; } = "";
    public LaboExtensionState State { get; init; }
    public string? Response { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public string? DecidedBy { get; init; }

    /// <summary>Odoo ticket created with the request (number and link), if Odoo is configured.</summary>
    public string? TicketReference { get; init; }

    public string? TicketUrl { get; init; }

    /// <summary>Owner of the environment (the requester, unless the request was made by an admin for them).</summary>
    public string OwnerName { get; init; } = "";

    /// <summary>False if the environment has been deleted since.</summary>
    public bool EnvironmentExists { get; init; } = true;

    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? DeleteAt { get; init; }
    public int Extensions { get; init; }

    /// <summary>Days added by an approval (duration of an extension, lab setting): the requests page does not have to read the settings.</summary>
    public int ExtensionDays { get; init; }

    /// <summary>Days before expiry when the due date turns into an alert (reminder before expiry, lab setting).</summary>
    public int ReminderDays { get; init; }
}

public sealed record LaboExtensionRequestCreate
{
    public string Reason { get; init; } = "";
}

public sealed record LaboExtensionDecision
{
    public string Response { get; init; } = "";
}

// ============================================================================================ Pool and capacity

/// <summary>VMs of the lab's Proxmox pool: those of the environments and those placed by hand by the infra team (shared VMs).</summary>
public sealed record LaboPoolVmDto
{
    /// <summary>VMID; 0 for another person's VM (read-only, without an identifier), except for an admin.</summary>
    public int VmId { get; init; }

    /// <summary>Lab datacenter (link to the VM page of a shared VM, for an admin).</summary>
    public string? DatacenterId { get; init; }

    public string Name { get; init; } = "";
    public string Status { get; init; } = "unknown";
    public string? Node { get; init; }

    /// <summary>Configured RAM, in bytes.</summary>
    public long MemTotal { get; init; }

    /// <summary>Environment of the VM, if it is a lab VM that the person can open (their own, or an admin).</summary>
    public string? EnvironmentId { get; init; }

    public string? EnvironmentName { get; init; }
    public string DeployedBy { get; init; } = "";
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? DeleteAt { get; init; }

    /// <summary>VM of the person (highlighted).</summary>
    public bool Mine { get; init; }

    /// <summary>VM placed by hand in the pool by the infra team (not a lab environment).</summary>
    public bool Shared { get; init; }
}

public sealed record LaboPoolDto
{
    public bool Configured { get; init; }
    public string Pool { get; init; } = "";
    public DatacenterRef? Datacenter { get; init; }
    public IReadOnlyList<LaboPoolVmDto> Vms { get; init; } = [];
}

/// <summary>Node as seen by the capacity safeguard (RAM in MB).</summary>
public sealed record LaboCapacityNodeDto
{
    public required string Name { get; init; }
    public bool Online { get; init; }
    public long MemUsedMb { get; init; }
    public long MemTotalMb { get; init; }

    /// <summary>RAM of the lab VMs that are off on this node: they will take it back at startup.</summary>
    public long LaboStoppedMb { get; init; }

    /// <summary>Node in maintenance (HA or application), with the reason: no lab VM is created on it.</summary>
    public string? Maintenance { get; init; }
}

/// <summary>Template as seen by the safeguard: where it is, its RAM, and whether its disks allow cloning to another node.</summary>
public sealed record LaboCapacityTemplateDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string? Node { get; init; }
    public long MemoryMb { get; init; }

    /// <summary>All its disks are on a shared storage: the clone can go to any online node.</summary>
    public bool SharedStorage { get; init; }

    /// <summary>Restricted view: largest RAM, in MB, that a VM from this template could receive on a node below its cap.</summary>
    public long PlaceableMb { get; init; }
}

/// <summary>Capacity state of the cluster and of the lab, and configured caps (input of <c>LaboCapacity.Check</c>).</summary>
public sealed record LaboCapacityDto
{
    public int ClusterRamMaxPercent { get; init; }
    public int NodeRamMaxPercent { get; init; }

    /// <summary>RAM cap of the lab in MB (0: none).</summary>
    public long LaboRamMaxMb { get; init; }

    /// <summary>RAM reserved by the environments not deleted (sum of their models).</summary>
    public long LaboReservedMb { get; init; }

    /// <summary>RAM of the environments being created whose VMs are not cloned yet (counted for the cluster, without a node).</summary>
    public long PendingMb { get; init; }

    /// <summary>View without node detail (see <c>LaboCapacity.Restrict</c>): the safeguard relies on <see cref="ClusterHeadroomMb"/> and on the room for each template.</summary>
    public bool Restricted { get; init; }

    /// <summary>Restricted view: RAM that the cluster can still receive below its cap, in MB.</summary>
    public long ClusterHeadroomMb { get; init; }

    public IReadOnlyList<LaboCapacityNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<LaboCapacityTemplateDto> Templates { get; init; } = [];
}

// ============================================================================================ Datacenters offered to the lab

/// <summary>
///     Datacenter offered in the lab settings: readable by whoever administers the lab, without "See the infrastructure" (no URL or
///     token), with the number of environments it carries (the lab datacenter does not change as long as some remain).
/// </summary>
public sealed record LaboDatacenterDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DatacenterProtection Protection { get; init; }

    /// <summary>Lab environments on this datacenter.</summary>
    public int Environments { get; init; }
}
