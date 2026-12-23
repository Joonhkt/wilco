namespace Entities.Models;

/// <summary>An assignment of a person (or a group of people) and the group of people that brings it to them (null: granted directly).</summary>
public sealed record ExplainAssignment(AssignmentDto Assignment, string? ViaPeopleGroup);

/// <summary>Everything "What does … have access to" needs: read by the API, never by the core (<see cref="Services.AccessExplainRules" />).</summary>
public sealed record ExplainInput
{
    public required string PrincipalId { get; init; }
    public string DisplayName { get; init; } = "";

    /// <summary>The target is a group of people ("granted to the group").</summary>
    public bool IsGroup { get; init; }

    public IReadOnlyList<ExplainAssignment> Assignments { get; init; } = [];

    /// <summary>Role → ticked functions (custom roles included).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Roles { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Role → displayed name.</summary>
    public IReadOnlyDictionary<string, string> RoleNames { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, ObjectGroupDto> ObjectGroups { get; init; } = new Dictionary<string, ObjectGroupDto>();

    /// <summary>Datacenter → name.</summary>
    public IReadOnlyDictionary<string, string> Datacenters { get; init; } = new Dictionary<string, string>();
}

/// <summary>Why a right exists: the role, the object group (and the chain of groups leading to it), the group of people.</summary>
/// <param name="RoleId">Role granted.</param>
/// <param name="RoleName">Name of the role.</param>
/// <param name="ObjectGroupId">Object group granted (null: right granted on "all", a datacenter, a pool, a VM or a client).</param>
/// <param name="ObjectGroupName">Name of the object group granted.</param>
/// <param name="Chain">Names of the object groups, from the group granted to the one that contains the object (only one: the group granted).</param>
/// <param name="PeopleGroupName">Group of people that brings the right (null: granted directly).</param>
public sealed record ExplainReason(string RoleId, string RoleName, string? ObjectGroupId, string? ObjectGroupName, IReadOnlyList<string> Chain,
    string? PeopleGroupName);

/// <summary>One line in French: what can be done, on what, and why (<see cref="Why" /> in plain text, <see cref="Reason" /> as data).</summary>
public sealed record ExplainLine(string Text, string Why, IReadOnlyList<string> Functions, IReadOnlyList<string> Objects, ExplainReason Reason);

/// <summary>The lines of a datacenter (<see cref="DatacenterId" />: null for "all datacenters" and whatever belongs to no datacenter).</summary>
public sealed record ExplainSection(string? DatacenterId, string Title, IReadOnlyList<ExplainLine> Lines);

/// <summary>"What does … have access to": per datacenter, what one sees and does with the reason why, and what stays closed.</summary>
public sealed record AccessExplanationDto
{
    public required string PrincipalId { get; init; }
    public string DisplayName { get; init; } = "";
    public bool IsGroup { get; init; }

    /// <summary>Blocked role: no right, whatever the others are.</summary>
    public bool Blocked { get; init; }

    /// <summary>No line: the person sees nothing.</summary>
    public bool SeesNothing { get; init; }

    public IReadOnlyList<ExplainSection> Sections { get; init; } = [];

    /// <summary>"Never" line: what stays closed, in plain text.</summary>
    public IReadOnlyList<string> Never { get; init; } = [];

    /// <summary>Sentence ready to display when <see cref="SeesNothing" />.</summary>
    public string Summary { get; init; } = "";
}

/// <summary>A card of a VM: its bridge (or VNet) and its VLAN.</summary>
public sealed record SuggestNic(string Bridge, int? Tag);

/// <summary>A VM of the pool and what it uses (read from its configuration).</summary>
public sealed record SuggestGuest(int VmId, string Name, IReadOnlyList<string> Storages, IReadOnlyList<SuggestNic> Nics, IReadOnlyList<string> Isos);

/// <summary>A network of the datacenter: its zone ("localnetwork" for a bridge) and its name.</summary>
public sealed record SuggestNetwork(string Zone, string Name);

/// <summary>What the wizard reads to suggest what a pool needs (<see cref="Services.AccessSuggestRules" />).</summary>
public sealed record SuggestInput
{
    public required string DatacenterId { get; init; }
    public required string Pool { get; init; }

    /// <summary>Name of the datacenter: it follows the name of each object kept in the group ("client-test (Labo)").</summary>
    public string DatacenterName { get; init; } = "";

    /// <summary>The VMs of the pool only.</summary>
    public IReadOnlyList<SuggestGuest> Guests { get; init; } = [];

    public IReadOnlyList<string> Storages { get; init; } = [];
    public IReadOnlyList<SuggestNetwork> Networks { get; init; } = [];

    /// <summary>Volume identifiers of the ISOs ("cephfs:iso/debian-13.iso").</summary>
    public IReadOnlyList<string> Isos { get; init; } = [];
}

/// <summary>Why the wizard suggests an object.</summary>
public enum SuggestReason
{
    /// <summary>The chosen pool itself.</summary>
    Pool,

    /// <summary>Same name as the pool: ticked by default.</summary>
    SameName,

    /// <summary>Used by VMs of the pool: suggested, unticked.</summary>
    UsedByVms
}

/// <summary>A suggested object: its kind, its member identifier, its label, ticked or not, and how many VMs use it.</summary>
public sealed record SuggestedObject(ObjectMemberType Type, string Id, string Label, bool Checked, SuggestReason Reason, int UsedByVms);

/// <summary>Suggestions of the "Give rights" wizard for a chosen VM pool.</summary>
public sealed record SuggestionsDto(string DatacenterId, string Pool, int VmCount, string GroupName, IReadOnlyList<SuggestedObject> Items, string DatacenterName = "");
