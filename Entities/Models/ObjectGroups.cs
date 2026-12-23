namespace Entities.Models;

/// <summary>
///     Nature of an object group member ("like the objects of a Stormshield"): any object that wilco knows, or another
///     group. What each nature gives access to: <see cref="Services.ObjectGroupRules.Kinds" />. Values are only added at the end (they are stored).
/// </summary>
public enum ObjectMemberType
{
    /// <summary>Another object group (its identifier): everything it gives access to; never itself, not even indirectly.</summary>
    Group,

    /// <summary>A whole datacenter (its identifier): like the former "datacenter" perimeter.</summary>
    Datacenter,

    /// <summary>A node ("dc/nœud"): its pages and actions, no VM.</summary>
    Node,

    /// <summary>A VM or a container ("dc/vmid").</summary>
    Vm,

    /// <summary>A VM pool ("dc/pool"): follows the VMs of the pool, present and future; a VM can be created in it.</summary>
    Pool,

    /// <summary>A template ("dc/vmid"): clone it.</summary>
    Template,

    /// <summary>An ISO ("dc/volid"): mount it.</summary>
    Iso,

    /// <summary>A storage ("dc/stockage"): create, move or back up a disk on it, see its free space.</summary>
    Storage,

    /// <summary>A network ("dc/zone[/vnet]", bridge "dc/localnetwork/pont[/vlan]"): connect a card to it; a zone covers its VNets.</summary>
    Network,

    /// <summary>A PBS server (its identifier): its datastores.</summary>
    PbsServer,

    /// <summary>A PBS datastore ("pbs/datastore[/espace de noms]"): the backups it contains.</summary>
    Datastore,

    /// <summary>A wilco firewall profile (its identifier): apply it to one's VMs.</summary>
    FirewallProfile,

    /// <summary>Docker host ("dc/vmid"): shortcut to the VM that carries Docker, same rights as a <see cref="Vm" /> member.</summary>
    DockerHost,

    /// <summary>A lab environment (its identifier).</summary>
    LaboEnvironment,

    /// <summary>A client (its identifier): like the former "client" perimeter.</summary>
    Client
}

/// <summary>An object of a group: its nature, its identifier (that of the perimeter, see <see cref="ObjectMemberType" />) and its label.</summary>
public sealed record ObjectGroupMemberDto
{
    public ObjectMemberType Type { get; init; }
    public required string Id { get; init; }

    /// <summary>Readable name when it was added ("dev (Lyon)"); otherwise the identifier.</summary>
    public string? Label { get; init; }

    /// <summary>"Not found": the object is no longer in the inventory (deleted in Proxmox); it no longer grants anything, remove it from the group.</summary>
    public bool NotFound { get; init; }
}

/// <summary>Object group: objects and other groups, given with a role (<see cref="ScopeType.Group" />) or to a key.</summary>
public sealed record ObjectGroupDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";

    /// <summary>Built-in group of a datacenter ("Datacenter Paris"): neither modified nor deleted; member of a group, never a parent.</summary>
    public bool BuiltIn { get; init; }

    /// <summary>Datacenter of a built-in group.</summary>
    public string? DatacenterId { get; init; }

    public IReadOnlyList<ObjectGroupMemberDto> Members { get; init; } = [];
}

/// <summary>Object group created or modified (Rights › Objects): name, description, member objects and groups (all replaced).</summary>
public sealed record ObjectGroupUpsertRequest
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<ObjectGroupMemberDto> Members { get; init; } = [];
}

/// <summary>An object found by the selector's search (taken from the inventory, never typed): <see cref="Detail" /> = its datacenter, its node…</summary>
public sealed record ObjectSearchResultDto(ObjectMemberType Type, string Id, string Label, string? Detail);

/// <summary>Who holds an object group: a person, a group of people (with a role), or an API/MCP key narrowed to this group.</summary>
public enum ObjectHolderKind
{
    Person,
    PeopleGroup,
    Key
}

/// <summary>
///     Person, group of people or key that reaches an object through an object group (<see cref="ViaGroupName" />); <see cref="Role" />: name
///     of the role (person, group); <see cref="Owner" />: the person who owns the key.
/// </summary>
public sealed record ObjectHolderDto
{
    public ObjectHolderKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Role { get; init; }
    public string? Owner { get; init; }
    public required string ViaGroupId { get; init; }
    public required string ViaGroupName { get; init; }
}

/// <summary>Group that contains an object, with the chain of names leading to it ("équipe-lyon, dev"): the first one is this group.</summary>
public sealed record ObjectUsageGroupDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool BuiltIn { get; init; }
    public IReadOnlyList<string> Chain { get; init; } = [];
}

/// <summary>"Where is it used?": groups that contain the object (or the group), and who reaches it through them.</summary>
public sealed record ObjectUsageDto
{
    public IReadOnlyList<ObjectUsageGroupDto> Groups { get; init; } = [];
    public IReadOnlyList<ObjectHolderDto> Holders { get; init; } = [];
}

/// <summary>
///     Before deleting a group: refused if it is given (<see cref="Given" />, named in <see cref="Refusal" />); otherwise the groups
///     it will be removed from (<see cref="Parents" />), who loses what through them (<see cref="Losers" />, <see cref="Objects" />).
/// </summary>
public sealed record ObjectGroupDeletePreviewDto
{
    public bool Allowed { get; init; }
    public string? Refusal { get; init; }
    public IReadOnlyList<ObjectHolderDto> Given { get; init; } = [];
    public IReadOnlyList<ObjectUsageGroupDto> Parents { get; init; } = [];
    public IReadOnlyList<ObjectHolderDto> Losers { get; init; } = [];
    public IReadOnlyList<ObjectGroupMemberDto> Objects { get; init; } = [];
}

/// <summary>"What it changes" before saving a group: objects added and removed (groups expanded), and who holds it, parents included.</summary>
public sealed record ObjectGroupChangeDto
{
    public IReadOnlyList<ObjectGroupMemberDto> Added { get; init; } = [];
    public IReadOnlyList<ObjectGroupMemberDto> Removed { get; init; } = [];
    public IReadOnlyList<ObjectHolderDto> Holders { get; init; } = [];
}
