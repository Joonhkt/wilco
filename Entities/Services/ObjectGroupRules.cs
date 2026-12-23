using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     What a member kind opens: the scope of the expanded rights (<see cref="Scope" />) and the functions that apply there. A
///     function of a role that does not apply there gives nothing on that member (Infra admin on a storage: using it, not
///     administering it).
/// </summary>
public sealed record ObjectMemberKind(ObjectMemberType Type, ScopeType Scope, IReadOnlyList<string> Functions)
{
    private readonly HashSet<string> _Functions = new(Functions, StringComparer.Ordinal);

    public bool Opens(string function) => _Functions.Contains(function);
}

/// <summary>
///     An object reached by expanding a group, and the chain of groups leading to it (from the expanded group to the group that
///     contains it).
/// </summary>
public sealed record ObjectGroupLeaf(ObjectGroupMemberDto Member, IReadOnlyList<string> Chain);

/// <summary>A group that contains an object or a group, directly (one-element chain) or through other groups ("équipe-lyon, through dev").</summary>
public sealed record ObjectGroupUse(string GroupId, IReadOnlyList<string> Chain);

/// <summary>
///     Pure core of object groups: member kinds and what they open, expansion of nested groups (union, each group seen once, finite
///     even on a database containing a loop), refusal of loops with their path, "where is it used".
/// </summary>
public static class ObjectGroupRules
{
    /// <summary>
    ///     "Use a storage": internal function, never to be checked, implied by Creation, Disks, Configuration and Backups (seeing its
    ///     free space comes with infrastructure). A member storage gives only those.
    /// </summary>
    public static IReadOnlyList<string> StorageUse { get; } =
        [Capabilities.Infrastructure, Capabilities.VmCreate, Capabilities.VmDisks, Capabilities.VmConfig, Capabilities.VmBackups];

    /// <summary>"Use a network": internal function, never to be checked, implied by Creation and Configuration.</summary>
    public static IReadOnlyList<string> NetworkUse { get; } = [Capabilities.Infrastructure, Capabilities.VmCreate, Capabilities.VmConfig];

    /// <summary>Mount an ISO: Creation and Configuration (CD drive).</summary>
    private static readonly string[] _IsoUse = [Capabilities.Infrastructure, Capabilities.VmCreate, Capabilities.VmConfig];

    private static readonly string[] _TemplateUse = [Capabilities.Infrastructure, Capabilities.VmCreate];

    /// <summary>Node: its pages, updates and maintenance (with the arming they require).</summary>
    private static readonly string[] _NodeUse = [Capabilities.Infrastructure, Capabilities.Arming, Capabilities.NodesUpdate, Capabilities.NodesMaintenance];

    private static readonly string[] _PbsUse = [Capabilities.Pbs, Capabilities.PbsOperate];
    private static readonly string[] _DatastoreUse = [Capabilities.Pbs, Capabilities.VmBackups];
    private static readonly string[] _FirewallProfileUse = [Capabilities.Infrastructure, Capabilities.VmConfig];
    private static readonly string[] _LaboEnvironmentUse = [Capabilities.LaboUse];

    /// <summary>"All storages" wildcard of a datacenter, only requested (clone without a chosen storage), never a group member.</summary>
    public const string Wildcard = "*";

    /// <summary>Each member kind (except <see cref="ObjectMemberType.Group" />, expanded) and what it opens.</summary>
    public static IReadOnlyDictionary<ObjectMemberType, ObjectMemberKind> Kinds => _Kinds.Value;

    private static readonly Lazy<Dictionary<ObjectMemberType, ObjectMemberKind>> _Kinds = new(() =>
    {
        IReadOnlyList<string> On(ScopeType scope, params string[] extra) =>
            [.. FunctionCatalog.All.Select(f => f.Id).Where(f => FunctionCatalog.ValidOn(f, scope) || extra.Contains(f, StringComparer.Ordinal))];
        ObjectMemberKind[] kinds =
        [
            // The whole datacenter also opens its lab and its PBS servers: using the lab is limited to the datacenter where it runs; a PBS, to the
            // datastores its storages write to (PbsReach).
            new(ObjectMemberType.Datacenter, ScopeType.Datacenter, On(ScopeType.Datacenter, Capabilities.LaboUse, Capabilities.Pbs, Capabilities.PbsOperate)),
            new(ObjectMemberType.Node, ScopeType.Node, _NodeUse),
            new(ObjectMemberType.Vm, ScopeType.Vm, On(ScopeType.Vm)),
            // Creation on a member pool (the VM is born there): only through a group, the old "pool" scope remains without creation.
            new(ObjectMemberType.Pool, ScopeType.Pool, On(ScopeType.Pool, Capabilities.VmCreate)),
            new(ObjectMemberType.Template, ScopeType.Template, _TemplateUse),
            new(ObjectMemberType.Iso, ScopeType.Iso, _IsoUse),
            new(ObjectMemberType.Storage, ScopeType.Storage, StorageUse),
            new(ObjectMemberType.Network, ScopeType.Network, NetworkUse),
            new(ObjectMemberType.PbsServer, ScopeType.PbsServer, _PbsUse),
            new(ObjectMemberType.Datastore, ScopeType.Datastore, _DatastoreUse),
            new(ObjectMemberType.FirewallProfile, ScopeType.FirewallProfile, _FirewallProfileUse),
            new(ObjectMemberType.DockerHost, ScopeType.Vm, On(ScopeType.Vm)),
            new(ObjectMemberType.LaboEnvironment, ScopeType.LaboEnvironment, _LaboEnvironmentUse),
            new(ObjectMemberType.Client, ScopeType.Client, On(ScopeType.Client))
        ];
        return kinds.ToDictionary(k => k.Type);
    });

    /// <summary>Scope and functions a member opens (not a group). Unknown kind or empty identifier: nothing.</summary>
    public static IEnumerable<(ScopeType Scope, string Id, ObjectMemberKind Kind)> Targets(ObjectGroupMemberDto member)
    {
        if (string.IsNullOrWhiteSpace(member.Id) || !Kinds.TryGetValue(member.Type, out var kind))
            yield break;
        yield return (kind.Scope, member.Id, kind);
    }

    /// <summary>
    ///     Does the function open something on at least one member kind (a role that has none cannot be given on a group)?
    /// </summary>
    public static bool ValidOnGroups(string function) => Kinds.Values.Any(k => k.Opens(function));

    /// <summary>Objects of a group and of its groups, step by step: an addition, each object once. Unknown group: nothing.</summary>
    public static IReadOnlyList<ObjectGroupMemberDto> Expand(IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId) =>
        [.. ExpandWithChains(groups, groupId).Select(l => l.Member)];

    /// <summary>
    ///     Expansion with the chain of each object ("What it has access to", "Where is it used"), breadth-first: the shortest chain.
    ///     Groups already seen are never taken again: the expansion always ends, even on a database containing a loop. Members of an
    ///     unknown kind, without an identifier, or missing groups are ignored.
    /// </summary>
    public static IReadOnlyList<ObjectGroupLeaf> ExpandWithChains(IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId)
    {
        var leaves = new List<ObjectGroupLeaf>();
        var seenGroups = new HashSet<string>(StringComparer.Ordinal) { groupId };
        var seenMembers = new HashSet<(ObjectMemberType, string)>();
        var pending = new Queue<(string Id, IReadOnlyList<string> Chain)>();
        pending.Enqueue((groupId, [groupId]));
        while (pending.TryDequeue(out var current))
        {
            if (!groups.TryGetValue(current.Id, out var group))
                continue;
            foreach (var member in group.Members)
            {
                if (string.IsNullOrWhiteSpace(member.Id) || !Enum.IsDefined(member.Type))
                    continue;
                if (member.Type == ObjectMemberType.Group)
                {
                    if (seenGroups.Add(member.Id))
                        pending.Enqueue((member.Id, [.. current.Chain, member.Id]));
                }
                else if (seenMembers.Add((member.Type, member.Id)))
                    leaves.Add(new ObjectGroupLeaf(member, current.Chain));
            }
        }

        return leaves;
    }

    /// <summary>
    ///     Does putting <paramref name="memberGroupId" /> into <paramref name="groupId" /> close a loop? Returns the path of the loop,
    ///     from the modified group to itself ("tests, dev, tests": dev already contains tests, which would contain dev); null if there
    ///     is none.
    /// </summary>
    public static IReadOnlyList<string>? FindCycle(IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId, string memberGroupId)
    {
        if (string.Equals(groupId, memberGroupId, StringComparison.Ordinal))
            return [groupId, groupId];
        var parent = new Dictionary<string, string>(StringComparer.Ordinal) { [memberGroupId] = "" };
        var pending = new Queue<string>([memberGroupId]);
        while (pending.TryDequeue(out var current))
        {
            if (!groups.TryGetValue(current, out var group))
                continue;
            foreach (var child in group.Members.Where(m => m.Type == ObjectMemberType.Group).Select(m => m.Id))
            {
                if (!parent.TryAdd(child, current))
                    continue;
                if (string.Equals(child, groupId, StringComparison.Ordinal))
                {
                    var path = new List<string> { groupId };
                    for (var at = current; at.Length > 0; at = parent[at])
                        path.Insert(1, at);
                    path.Add(groupId);
                    return path;
                }

                pending.Enqueue(child);
            }
        }

        return null;
    }

    /// <summary>
    ///     Group saved with these members (<paramref name="edited" />, in place of its version in the database): the first loop it
    ///     closes, or null. To call within the save transaction, on the groups read again.
    /// </summary>
    public static IReadOnlyList<string>? FindCycle(IReadOnlyDictionary<string, ObjectGroupDto> groups, ObjectGroupDto edited)
    {
        var updated = new Dictionary<string, ObjectGroupDto>(groups, StringComparer.Ordinal) { [edited.Id] = edited };
        return edited.Members.Where(m => m.Type == ObjectMemberType.Group)
            .Select(m => FindCycle(updated, edited.Id, m.Id))
            .FirstOrDefault(path => path is not null);
    }

    /// <summary>Start of the identifier of a built-in group ("dc:&lt;datacenterId&gt;"): never that of a saved group (GUID).</summary>
    public const string BuiltInPrefix = "dc:";

    /// <summary>Identifier of the built-in group of a datacenter: computed, never saved; follows the datacenter (name, deletion).</summary>
    public static string BuiltInId(string datacenterId) => BuiltInPrefix + datacenterId;

    /// <summary>Datacenter of a built-in group ("dc:lyon" → "lyon"); null for another group.</summary>
    public static string? BuiltInDatacenter(string groupId) =>
        groupId.StartsWith(BuiltInPrefix, StringComparison.Ordinal) && groupId.Length > BuiltInPrefix.Length ? groupId[BuiltInPrefix.Length..] : null;

    /// <summary>
    ///     Kinds offered by the object picker: everything a group can contain and wilco's inventory can list.
    ///     The Docker host shows through its VM, the PBS datastore through its server.
    /// </summary>
    public static IReadOnlyList<ObjectMemberType> Searchable { get; } =
    [
        ObjectMemberType.Group, ObjectMemberType.Datacenter, ObjectMemberType.Node, ObjectMemberType.Pool, ObjectMemberType.Vm, ObjectMemberType.Template,
        ObjectMemberType.Storage, ObjectMemberType.Network, ObjectMemberType.Iso, ObjectMemberType.PbsServer, ObjectMemberType.Datastore,
        ObjectMemberType.FirewallProfile, ObjectMemberType.DockerHost, ObjectMemberType.LaboEnvironment, ObjectMemberType.Client
    ];

    /// <summary>Name of a member kind in a sentence ("pool", "storage", "VM"): audit, "What it changes".</summary>
    public static string TypeLabel(ObjectMemberType type) => type switch
    {
        ObjectMemberType.Group => Messages.ObjectMemberType_Group,
        ObjectMemberType.Datacenter => Messages.ObjectMemberType_Datacenter,
        ObjectMemberType.Node => Messages.ObjectMemberType_Node,
        ObjectMemberType.Vm => Messages.ObjectMemberType_Vm,
        ObjectMemberType.Pool => Messages.ObjectMemberType_Pool,
        ObjectMemberType.Template => Messages.ObjectMemberType_Template,
        ObjectMemberType.Iso => Messages.ObjectMemberType_Iso,
        ObjectMemberType.Storage => Messages.ObjectMemberType_Storage,
        ObjectMemberType.Network => Messages.ObjectMemberType_Network,
        ObjectMemberType.PbsServer => Messages.ObjectMemberType_PbsServer,
        ObjectMemberType.Datastore => Messages.ObjectMemberType_Datastore,
        ObjectMemberType.FirewallProfile => Messages.ObjectMemberType_FirewallProfile,
        ObjectMemberType.DockerHost => Messages.ObjectMemberType_DockerHost,
        ObjectMemberType.LaboEnvironment => Messages.ObjectMemberType_LaboEnvironment,
        ObjectMemberType.Client => Messages.ObjectMemberType_Client,
        _ => type.ToString()
    };

    /// <summary>Kinds whose identifier starts with that of their datacenter ("dc/…").</summary>
    public static bool InDatacenter(ObjectMemberType type) => type is ObjectMemberType.Node or ObjectMemberType.Vm or ObjectMemberType.Pool
        or ObjectMemberType.Template or ObjectMemberType.Iso or ObjectMemberType.Storage or ObjectMemberType.Network or ObjectMemberType.DockerHost;

    /// <summary>Datacenter of a member: itself (datacenter), the start of its identifier, or null (group, PBS, profile, lab, client).</summary>
    public static string? DatacenterOf(ObjectGroupMemberDto member) => member.Type switch
    {
        ObjectMemberType.Datacenter => member.Id,
        _ when InDatacenter(member.Type) && member.Id.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash => member.Id[..slash],
        _ => null
    };

    /// <summary>Object groups of an API/MCP key ("Perimeter" column, comma-separated identifiers); null or empty: none.</summary>
    public static IReadOnlyList<string> KeyGroups(string? perimeter) =>
        string.IsNullOrWhiteSpace(perimeter) ? [] : [.. perimeter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     "What it changes": objects reached (groups expanded) that <paramref name="edited" /> adds and removes compared with the saved
    ///     version (absent: everything is added).
    /// </summary>
    public static (IReadOnlyList<ObjectGroupMemberDto> Added, IReadOnlyList<ObjectGroupMemberDto> Removed) Changes(
        IReadOnlyDictionary<string, ObjectGroupDto> groups, ObjectGroupDto edited)
    {
        var before = groups.ContainsKey(edited.Id) ? Expand(groups, edited.Id) : [];
        var after = Expand(new Dictionary<string, ObjectGroupDto>(groups, StringComparer.Ordinal) { [edited.Id] = edited }, edited.Id);
        var beforeKeys = before.Select(m => (m.Type, m.Id)).ToHashSet();
        var afterKeys = after.Select(m => (m.Type, m.Id)).ToHashSet();
        return ([.. after.Where(m => !beforeKeys.Contains((m.Type, m.Id)))], [.. before.Where(m => !afterKeys.Contains((m.Type, m.Id)))]);
    }

    /// <summary>A built-in group never contains a group, and cannot be modified (its only row: its whole datacenter).</summary>
    public static bool CanContainGroups(ObjectGroupDto group) => !group.BuiltIn;

    /// <summary>Built-in group of a datacenter ("Datacenter Paris"): the whole datacenter, not modifiable.</summary>
    public static ObjectGroupDto ForDatacenter(string groupId, string datacenterId, string name) => new()
    {
        Id = groupId, Name = name, BuiltIn = true, DatacenterId = datacenterId,
        Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = datacenterId, Label = name }]
    };

    /// <summary>
    ///     Groups that contain this object (or this group: <see cref="ObjectMemberType.Group" />), directly or through other groups, with
    ///     the shortest chain (from the group found to the group that contains it directly). Each group once; finite even with a loop.
    ///     Membership in the strict sense: a VM covered by its member pool or datacenter does not appear.
    /// </summary>
    public static IReadOnlyList<ObjectGroupUse> UsedBy(IReadOnlyDictionary<string, ObjectGroupDto> groups, ObjectMemberType type, string id)
    {
        var parents = groups.Values
            .SelectMany(g => g.Members.Where(m => m.Type == ObjectMemberType.Group).Select(m => (Child: m.Id, Parent: g.Id)))
            .ToLookup(p => p.Child, p => p.Parent, StringComparer.Ordinal);
        var uses = new List<ObjectGroupUse>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (type == ObjectMemberType.Group)
            seen.Add(id);
        var pending = new Queue<ObjectGroupUse>();
        foreach (var direct in groups.Values.Where(g => g.Members.Any(m => m.Type == type && string.Equals(m.Id, id, StringComparison.Ordinal)))
                     .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            if (seen.Add(direct.Id))
                pending.Enqueue(new ObjectGroupUse(direct.Id, [direct.Id]));
        while (pending.TryDequeue(out var use))
        {
            uses.Add(use);
            foreach (var parent in parents[use.GroupId])
                if (seen.Add(parent))
                    pending.Enqueue(new ObjectGroupUse(parent, [parent, .. use.Chain]));
        }

        return uses;
    }

    /// <summary>
    ///     "Loop refused: "dev" already contains "tests", which contains "dev"": the path of <c>FindCycle</c> (modified group, added
    ///     member, …, modified group) said with the names from <paramref name="name" />. Shared by the API (refusal) and the screen's
    ///     picker.
    /// </summary>
    public static string CycleMessage(IReadOnlyList<string> path, Func<string, string> name)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(name);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (path.Count <= 2)
            return string.Format(culture, Messages.ObjectGroups_Error_Self, name(path[0]));
        var words = string.Format(culture, Messages.ObjectGroups_Cycle_First, name(path[1]), name(path[2]))
                    + string.Concat(path.Skip(3).Select(p => string.Format(culture, Messages.ObjectGroups_Cycle_Next, name(p))));
        return string.Format(culture, Messages.ObjectGroups_Error_Cycle, words);
    }
}
