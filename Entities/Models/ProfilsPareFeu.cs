namespace Entities.Models;

/// <summary>
///     Rule of a firewall profile (Tools › Firewall profiles): like a Proxmox rule, without a position;
///     ports, source and destination may reference a profile variable ("{ports}"), replaced by the answer given when applying.
/// </summary>
public sealed record FirewallProfileRuleDto
{
    /// <summary>in or out.</summary>
    public string Type { get; init; } = "in";

    /// <summary>ACCEPT, DROP or REJECT.</summary>
    public string Action { get; init; } = "ACCEPT";

    public bool Enabled { get; init; } = true;
    public string? Macro { get; init; }
    public string? Proto { get; init; }
    public string? Dport { get; init; }
    public string? Source { get; init; }
    public string? Dest { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Variable asked for when applying a profile: ports ("8080,8443") or address (IP, network, alias, "+name" list).</summary>
public sealed record FirewallProfileVariableDto
{
    /// <summary>Name referenced in the rules between braces (lowercase letters, digits, hyphen).</summary>
    public string Name { get; init; } = "";

    public string Label { get; init; } = "";

    /// <summary><see cref="FirewallProfileVariableKinds.Ports" /> or <see cref="FirewallProfileVariableKinds.Address" />.</summary>
    public string Kind { get; init; } = FirewallProfileVariableKinds.Ports;

    /// <summary>Suggested answer; empty: the person must answer if <see cref="Required" />.</summary>
    public string? Default { get; init; }

    public bool Required { get; init; }
}

public static class FirewallProfileVariableKinds
{
    public const string Ports = "ports";
    public const string Address = "adresse";
}

/// <summary>Saved profile: its key (mark of the rules it sets), its version (+1 at each change) and the number of targets that have it.</summary>
public sealed record FirewallProfileDto
{
    /// <summary>Stable key: <c>[wilco-profil:clé]</c> mark at the start of the note of each rule set.</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }
    public string? Description { get; init; }

    /// <summary>Built-in template it comes from (null: created by a person); used by "Restore templates".</summary>
    public string? BuiltinKey { get; init; }

    public int Version { get; init; } = 1;

    /// <summary>Inbound policy set; null: "Do not change".</summary>
    public string? PolicyIn { get; init; }

    /// <summary>Outbound policy set; null: "Do not change".</summary>
    public string? PolicyOut { get; init; }

    /// <summary>The firewall of the target is enabled when applying.</summary>
    public bool EnableFirewall { get; init; }

    public IReadOnlyList<FirewallProfileRuleDto> Rules { get; init; } = [];
    public IReadOnlyList<FirewallProfileVariableDto> Variables { get; init; } = [];
    public DateTimeOffset UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }

    /// <summary>Targets (VMs, nodes, datacenters) that received it.</summary>
    public int TargetCount { get; init; }
}

/// <summary>Profile created or edited.</summary>
public sealed record FirewallProfileRequest
{
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string? PolicyIn { get; init; }
    public string? PolicyOut { get; init; }
    public bool EnableFirewall { get; init; }
    public IReadOnlyList<FirewallProfileRuleDto> Rules { get; init; } = [];
    public IReadOnlyList<FirewallProfileVariableDto> Variables { get; init; } = [];

    /// <summary>Edit: version shown in the window (<see cref="FirewallProfileDto.Version" />), refused if somebody saved since; null: nothing shown.</summary>
    public int? Version { get; init; }
}

/// <summary>Where a profile applies: everywhere Proxmox has a firewall.</summary>
public enum FirewallTargetKind
{
    Guest,
    Node,
    Datacenter
}

/// <summary>A target: a VM or LXC (<see cref="VmId" />), a node (<see cref="Node" />) or the datacenter.</summary>
public sealed record FirewallProfileTarget
{
    public FirewallTargetKind Kind { get; init; }
    public string DatacenterId { get; init; } = "";
    public int? VmId { get; init; }
    public string? Node { get; init; }

    /// <summary>
    ///     VM: name shown in the preview (null: nothing shown); read again from Proxmox before applying, another VM that took over the number is
    ///     never touched ("is no longer the one confirmed").
    /// </summary>
    public string? GuestName { get; init; }

    /// <summary>Stable identifier of the target ("dc/vm/101", "dc/node/pve1", "dc"): key of the recorded applications.</summary>
    public string Id => Kind switch
    {
        FirewallTargetKind.Guest => $"{DatacenterId}/vm/{VmId}",
        FirewallTargetKind.Node => $"{DatacenterId}/node/{Node}",
        _ => DatacenterId
    };
}

/// <summary>A chosen profile and its answers (variable name → value).</summary>
public sealed record FirewallProfileChoice
{
    public string Key { get; init; } = "";
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    /// <summary>Version shown (<see cref="FirewallProfileDto.Version" />), refused if the profile changed since; null: nothing shown.</summary>
    public int? Version { get; init; }
}

/// <summary>Apply one or more combined profiles to one or more targets.</summary>
public sealed record FirewallProfileApplyRequest
{
    public IReadOnlyList<FirewallProfileTarget> Targets { get; init; } = [];
    public IReadOnlyList<FirewallProfileChoice> Profiles { get; init; } = [];

    /// <summary>Check "Proxmox firewall" on the cards of a VM that lack it (without it, its rules filter nothing).</summary>
    public bool TickNicFirewall { get; init; }
}

/// <summary>What happens to a rule in the preview.</summary>
public enum FirewallProfileLineState
{
    /// <summary>Set by the profile, absent before.</summary>
    Added,

    /// <summary>Set by the profile, identical to the one already there.</summary>
    Same,

    /// <summary>Rule of the same profile removed (replaced).</summary>
    Replaced,

    /// <summary>Rule written by hand or by another profile: never touched.</summary>
    Kept
}

/// <summary>Preview row: the rule (note without the mark) and the profile that sets it.</summary>
public sealed record FirewallProfileLineDto
{
    public required FirewallRuleDto Rule { get; init; }
    public FirewallProfileLineState State { get; init; }
    public string? ProfileKey { get; init; }
}

/// <summary>Preview of a target: its name, the rows, the policies set, the warnings, or the refusal.</summary>
public sealed record FirewallProfileTargetPreviewDto
{
    public required FirewallProfileTarget Target { get; init; }
    public required string Name { get; init; }
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<FirewallProfileLineDto> Lines { get; init; } = [];
    public string? PolicyIn { get; init; }
    public string? PolicyOut { get; init; }
    public bool EnableFirewall { get; init; }

    /// <summary>Cards of a VM without "Proxmox firewall" (net0…): the rules filter nothing for them.</summary>
    public IReadOnlyList<string> NicsWithoutFirewall { get; init; } = [];

    /// <summary>Nothing changes (rules and options already those of the profiles; cards to check aside).</summary>
    public bool Unchanged { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Refusal (missing answer, policy conflict, unreadable target, wilco access cut off); null: can be applied.</summary>
    public string? Error { get; init; }
}

public sealed record FirewallProfilePreviewDto
{
    public IReadOnlyList<FirewallProfileTargetPreviewDto> Targets { get; init; } = [];
}

/// <summary>Jobs started (one per datacenter, one step per target).</summary>
public sealed record FirewallProfileJobsDto
{
    public IReadOnlyList<JobDto> Jobs { get; init; } = [];
}

/// <summary>Saved profile and the automatic update of its targets that it started.</summary>
public sealed record FirewallProfileSaveDto
{
    public required FirewallProfileDto Profile { get; init; }
    public IReadOnlyList<JobDto> Jobs { get; init; } = [];

    /// <summary>Vanished targets (deleted VM, node, datacenter) whose application was removed by this save.</summary>
    public int RemovedTargets { get; init; }
}

/// <summary>A profile set on a target: version applied, answers given, to be updated.</summary>
public sealed record FirewallProfileApplicationDto
{
    public required FirewallProfileTarget Target { get; init; }
    public string? TargetName { get; init; }
    public required string ProfileKey { get; init; }
    public int AppliedVersion { get; init; }
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
    public bool Outdated { get; init; }
    public DateTimeOffset AppliedAt { get; init; }
}
