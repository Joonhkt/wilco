using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the rights model: features of each role (built-in or custom), effective rights of a person (their assignments and
///     those of their groups), authorization roles that follow from them, and check of a feature on a scope (all, datacenter, pool,
///     VM, customer, lab).
/// </summary>
public static class AccessRules
{

    /// <summary>Identifier of a pool scope: "&lt;datacenterId&gt;/&lt;pool&gt;".</summary>
    public static string PoolScopeId(string datacenterId, string pool) => $"{datacenterId}/{pool}";

    /// <summary>Identifier of a VM scope: "&lt;datacenterId&gt;/&lt;vmid&gt;".</summary>
    public static string VmScopeId(string datacenterId, int vmId) => $"{datacenterId}/{vmId}";

    /// <summary>
    ///     Identifier of a scope or a member of an object group whose VM or pool ended: "~&lt;datacenterId&gt;/&lt;vmid&gt;" names nothing, so the next
    ///     VM of the number gets nothing from it.
    /// </summary>
    public static string Suspended(string scopeId) => "~" + scopeId;

    public static bool IsSuspended(string scopeId)
    {
        ArgumentNullException.ThrowIfNull(scopeId);
        return scopeId.StartsWith('~');
    }

    /// <summary>Identifier of a node that is a member of an object group: "&lt;datacenterId&gt;/&lt;node&gt;".</summary>
    public static string NodeScopeId(string datacenterId, string node) => $"{datacenterId}/{node}";

    /// <summary>Identifier of a member storage: "&lt;datacenterId&gt;/&lt;storage&gt;".</summary>
    public static string StorageScopeId(string datacenterId, string storage) => $"{datacenterId}/{storage}";

    /// <summary>Zone of the bridges and VLANs of a node, outside SDN (Proxmox path <c>/sdn/zones/localnetwork</c>).</summary>
    public const string LocalNetworkZone = "localnetwork";

    /// <summary>
    ///     Identifier of a member network: "&lt;datacenterId&gt;/&lt;zone&gt;[/&lt;vnet&gt;[/&lt;vlan&gt;]]"; a bridge is a VNet of the
    ///     <see cref="LocalNetworkZone" /> zone. A network covers those it is the beginning of (a zone, its VNets).
    /// </summary>
    public static string NetworkScopeId(string datacenterId, string zone, string? vnet = null, int? vlan = null) =>
        string.IsNullOrEmpty(vnet) ? $"{datacenterId}/{zone}"
        : vlan is null ? $"{datacenterId}/{zone}/{vnet}"
        : $"{datacenterId}/{zone}/{vnet}/{vlan.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Identifier of a member ISO: "&lt;datacenterId&gt;/&lt;volid&gt;" ("dc/cephfs:iso/debian.iso").</summary>
    public static string IsoScopeId(string datacenterId, string volumeId) => $"{datacenterId}/{volumeId}";

    /// <summary>Identifier of a member PBS datastore: "&lt;pbs&gt;/&lt;datastore&gt;[/&lt;namespace&gt;]"; a datastore covers its namespaces.</summary>
    public static string DatastoreScopeId(string pbsId, string datastore, string? ns = null) =>
        string.IsNullOrEmpty(ns) ? $"{pbsId}/{datastore}" : $"{pbsId}/{datastore}/{ns}";

    /// <summary>
    ///     Datacenter of a pool or VM scope or of an object of a datacenter (node, storage, network, ISO, template): "dc/acme" → "dc"; a
    ///     datacenter: itself; otherwise null (customer, lab, PBS, firewall profile).
    /// </summary>
    public static string? DatacenterOf(ScopeType scopeType, string? scopeId) =>
        scopeType is ScopeType.Pool or ScopeType.Vm or ScopeType.Node or ScopeType.Storage or ScopeType.Network or ScopeType.Iso or ScopeType.Template
        && scopeId is not null && scopeId.IndexOf('/', StringComparison.Ordinal) is > 0 and var slash
            ? scopeId[..slash]
            : scopeType == ScopeType.Datacenter ? scopeId : null;

    /// <summary>Effective rights with the original features of the built-in roles (without custom roles).</summary>
    public static IReadOnlyList<AccessGrant> Grants(IEnumerable<AssignmentDto> assignments) => Grants(assignments, FunctionCatalog.DefaultRoleFunctions);

    /// <summary>
    ///     Features × scopes of a set of assignments, with the features of each role (<paramref name="roles" />: identifier → checked
    ///     features; Infra admin always has all features). A feature implies its own on the same scope; a feature only applies
    ///     to the scopes it declares (Infra admin on a datacenter does not give administration); an "all" scope absorbs
    ///     the narrower scopes of the same feature. An unknown (deleted) role gives nothing. Blocked prevails: nothing at all
    ///     (<see cref="IsBlocked" />).
    /// </summary>
    public static IReadOnlyList<AccessGrant> Grants(IEnumerable<AssignmentDto> assignments, IReadOnlyDictionary<string, IReadOnlyList<string>> roles) =>
        Grants(assignments, roles, null);

    /// <summary>
    ///     Like <see cref="Grants(IEnumerable{AssignmentDto}, IReadOnlyDictionary{string, IReadOnlyList{string}})" />, with the object groups
    ///     (identifier → group): an assignment on a group (<see cref="ScopeType.Group" />) expands into rights on each of its
    ///     objects and those of its groups (<see cref="ObjectGroupRules.Expand" />), each feature only where it applies
    ///     (<see cref="ObjectMemberKind" />). Several groups add up; none forbids. Unknown group, or no groups: nothing.
    /// </summary>
    public static IReadOnlyList<AccessGrant> Grants(IEnumerable<AssignmentDto> assignments, IReadOnlyDictionary<string, IReadOnlyList<string>> roles,
        IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        var list = assignments as IReadOnlyCollection<AssignmentDto> ?? [.. assignments];
        if (IsBlocked(list))
            return [];
        var grants = new List<AccessGrant>();
        foreach (var assignment in list)
        {
            var declared = assignment.Profile == Profiles.AdminInfra
                ? Capabilities.All
                : roles.GetValueOrDefault(assignment.Profile) ?? FunctionCatalog.LegacyFunctions(assignment.Profile) ?? [];
            var scope = assignment.ScopeType;
            if (scope == ScopeType.Group)
            {
                if (groups is not null && assignment.ScopeId is not null)
                    grants.AddRange(Unfold(FunctionCatalog.Expand(declared), groups, assignment.ScopeId));
                continue;
            }

            foreach (var function in FunctionCatalog.Expand(declared).Where(f => FunctionCatalog.ValidOn(f, scope)))
                grants.Add(new AccessGrant(function, scope, scope is ScopeType.All or ScopeType.Labo ? null : assignment.ScopeId, assignment.ScopeLabel));
        }

        var global = grants.Where(g => g.ScopeType == ScopeType.All).Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        return grants
            .Where(g => g.ScopeType == ScopeType.All || !global.Contains(g.Capability))
            .DistinctBy(g => (g.Capability, g.ScopeType, g.ScopeId))
            .OrderBy(g => FunctionCatalog.Rank(g.Capability))
            .ThenBy(g => g.ScopeType)
            .ThenBy(g => g.ScopeLabel ?? g.ScopeId, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    ///     Features given by the person's roles on any scope (object groups included, even without an object of the right type);
    ///     nothing if Blocked. Used to say "object missing from your groups" rather than "right to request".
    /// </summary>
    public static IReadOnlyList<string> HeldFunctions(IEnumerable<AssignmentDto> assignments, IReadOnlyDictionary<string, IReadOnlyList<string>> roles)
    {
        var list = assignments as IReadOnlyCollection<AssignmentDto> ?? [.. assignments];
        return IsBlocked(list)
            ? []
            : [.. list.SelectMany(a => FunctionCatalog.Expand(a.Profile == Profiles.AdminInfra
                    ? Capabilities.All : roles.GetValueOrDefault(a.Profile) ?? FunctionCatalog.LegacyFunctions(a.Profile) ?? []))
                .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Rights of an expanded object group: each feature on each object where it applies, label of the object.</summary>
    private static IEnumerable<AccessGrant> Unfold(IReadOnlyList<string> functions, IReadOnlyDictionary<string, ObjectGroupDto> groups, string groupId) =>
        from leaf in ObjectGroupRules.ExpandWithChains(groups, groupId)
        from target in ObjectGroupRules.Targets(leaf.Member)
        from function in functions
        where target.Kind.Opens(function)
        select new AccessGrant(function, target.Scope, target.Id, leaf.Member.Label ?? leaf.Member.Id);

    /// <summary>
    ///     Rights add up, except for one prohibition: the Blocked role, given to the person or to one of their groups, cancels all the
    ///     others (roles, groups, token).
    /// </summary>
    public static bool IsBlocked(IEnumerable<AssignmentDto> assignments) => assignments.Any(a => a.Profile == Profiles.Bloque);

    /// <summary>Roles given on "all" or on the lab: the only ones from which the lab reads quota, reserved templates and VLAN.</summary>
    public static IReadOnlyList<string> LaboProfiles(IEnumerable<AssignmentDto> assignments) => LaboProfiles(assignments, null);

    /// <summary>
    ///     Like <see cref="LaboProfiles(IEnumerable{AssignmentDto})" />, with the object groups: a role given on a group that
    ///     contains a datacenter or a lab environment counts too (the lab follows its datacenter; <see cref="LaboAccessRules" /> says where).
    /// </summary>
    public static IReadOnlyList<string> LaboProfiles(IEnumerable<AssignmentDto> assignments, IReadOnlyDictionary<string, ObjectGroupDto>? groups) =>
    [
        .. assignments.Where(a => a.ScopeType is ScopeType.All or ScopeType.Labo
                                  || (groups is not null && a.ScopeType == ScopeType.Group && a.ScopeId is not null
                                      && ObjectGroupRules.Expand(groups, a.ScopeId).Any(m => m.Type is ObjectMemberType.Datacenter or ObjectMemberType.LaboEnvironment)))
            .Select(a => a.Profile).Distinct(StringComparer.Ordinal)
    ];

    /// <summary>Spaces visible with these rights: Infrastructure (an infrastructure feature), Lab, Customers.</summary>
    public static IReadOnlyList<string> SpacesOf(IReadOnlyCollection<AccessGrant> grants) =>
        FunctionCatalog.SpacesOf(grants.Select(g => g.Capability).Distinct(StringComparer.Ordinal));

    /// <summary>
    ///     Derived authorization roles: that of each feature given (<see cref="UserRoles.Of" />), whatever its scope (the
    ///     fine-grained scope is then checked by the API); plus the full base role (DevOps) for whoever has all features on "all".
    /// </summary>
    public static IReadOnlyList<string> RolesOf(IReadOnlyCollection<AccessGrant> grants)
    {
        var functions = grants.Select(g => g.Capability).Distinct(StringComparer.Ordinal).OrderBy(FunctionCatalog.Rank).ToList();
        var roles = functions.Where(FunctionCatalog.IsKnown).Select(UserRoles.Of).ToList();
        var everywhere = grants.Where(g => g.ScopeType == ScopeType.All).Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        if (Capabilities.All.All(everywhere.Contains))
            roles.Insert(0, UserRoles.DevOps);
        return roles;
    }

    /// <summary>
    ///     The base roles (Entra or configuration account) keep what they gave, on "all": DevOps and IT = Infra admin,
    ///     Proxmox = all infrastructure features (<see cref="FunctionCatalog.LegacyProxmoxFunctions" />: Infra operator plus
    ///     migration, HA, disks, configuration, snapshot deletion, tools, node updates, PBS), Support = Infra read.
    /// </summary>
    public static IReadOnlyList<AssignmentDto> FromLegacyRoles(string principalId, IEnumerable<string> roles)
    {
        var list = roles.ToList();
        var profiles = new List<string>();
        if (list.Any(r => r is UserRoles.DevOps or UserRoles.IT))
            profiles.Add(Profiles.AdminInfra);
        if (list.Contains(UserRoles.Proxmox))
            profiles.Add(FunctionCatalog.LegacyProxmoxRole);
        if (list.Contains(UserRoles.Support))
            profiles.Add(Profiles.LectureInfra);
        return [.. profiles.Select(p => new AssignmentDto { PrincipalId = principalId, Profile = p, ScopeType = ScopeType.All })];
    }

    /// <summary>
    ///     Does the feature apply to this scope? "All" covers everything; a datacenter covers its pools, its customers and its VMs
    ///     (<paramref name="datacenterId" />); a pool covers its VMs (<paramref name="pool" />, with the datacenter); otherwise same kind and
    ///     same identifier.
    /// </summary>
    public static bool Allows(IEnumerable<AccessGrant> grants, string capability, ScopeType scopeType, string? scopeId, string? datacenterId = null,
        string? pool = null)
    {
        var poolScope = datacenterId is not null && !string.IsNullOrEmpty(pool) ? PoolScopeId(datacenterId, pool) : null;
        return grants.Any(g => g.Capability == capability
                               && (g.ScopeType == ScopeType.All
                                   || (g.ScopeType == scopeType && string.Equals(g.ScopeId, scopeId, StringComparison.Ordinal))
                                   || (g.ScopeType == ScopeType.Datacenter && datacenterId is not null
                                                                           && string.Equals(g.ScopeId, datacenterId, StringComparison.Ordinal))
                                   || (g.ScopeType == ScopeType.Pool && poolScope is not null && string.Equals(g.ScopeId, poolScope, StringComparison.Ordinal))
                                   || (g.ScopeType == ScopeType.Labo && scopeType == ScopeType.Labo)
                                   // Template that is a member of a group: seen and cloned like a member VM, nothing else.
                                   || (g.ScopeType == ScopeType.Template && scopeType == ScopeType.Vm && _TemplateMemberFunctions.Contains(capability)
                                       && string.Equals(g.ScopeId, scopeId, StringComparison.Ordinal))
                                   || CoversResource(g, scopeType, scopeId)));
    }

    /// <summary>
    ///     Objects that contain others: a zone its VNets (a bridge its VLANs), a PBS server its datastores, a datastore its
    ///     namespaces.
    /// </summary>
    private static bool CoversResource(AccessGrant grant, ScopeType scopeType, string? scopeId)
    {
        if (scopeId is null || grant.ScopeId is null)
            return false;
        return (grant.ScopeType, scopeType) is (ScopeType.Network, ScopeType.Network) or (ScopeType.Datastore, ScopeType.Datastore)
                   or (ScopeType.PbsServer, ScopeType.Datastore)
               && scopeId.StartsWith(grant.ScopeId + "/", StringComparison.Ordinal);
    }

    /// <summary>
    ///     "View as" limited to one's own rights: the rights of the person viewed, reduced to what the caller has themselves. A feature
    ///     seen on a scope the caller covers is kept; otherwise only the caller's narrower scopes for that
    ///     feature remain (seen on "all", caller on a datacenter → that datacenter). A VM they only cover through a pool is left out (cautious).
    /// </summary>
    public static IReadOnlyList<AccessGrant> Within(IEnumerable<AccessGrant> seen, IReadOnlyCollection<AccessGrant> own)
    {
        var kept = new List<AccessGrant>();
        foreach (var grant in seen)
        {
            if (Allows(own, grant.Capability, grant.ScopeType, grant.ScopeId, DatacenterOf(grant.ScopeType, grant.ScopeId)))
                kept.Add(grant);
            else
                kept.AddRange(own.Where(o => o.Capability == grant.Capability && Contains(grant, o)));
        }

        return kept.DistinctBy(g => (g.Capability, g.ScopeType, g.ScopeId)).OrderBy(g => FunctionCatalog.Rank(g.Capability)).ThenBy(g => g.ScopeType).ToList();
    }

    /// <summary>Does the scope <paramref name="outer" /> contain <paramref name="inner" />?</summary>
    private static bool Contains(AccessGrant outer, AccessGrant inner) => outer.ScopeType switch
    {
        ScopeType.All => true,
        ScopeType.Datacenter => string.Equals(DatacenterOf(inner.ScopeType, inner.ScopeId), outer.ScopeId, StringComparison.Ordinal),
        _ => (inner.ScopeType == outer.ScopeType && string.Equals(inner.ScopeId, outer.ScopeId, StringComparison.Ordinal))
             || CoversResource(outer, inner.ScopeType, inner.ScopeId)
    };

    /// <summary>Rights seen through "View as", limited to those of the caller (spaces and roles recomputed).</summary>
    public static EffectiveAccessDto ViewedBy(EffectiveAccessDto seen, IReadOnlyCollection<AccessGrant> own)
    {
        var grants = Within(seen.Grants, own);
        return seen with { Grants = grants, Spaces = SpacesOf(grants), Roles = RolesOf(grants), ViewAs = true };
    }

    /// <summary>Rights limited to these features (restricted API token): scopes kept, spaces and roles recomputed.</summary>
    public static EffectiveAccessDto LimitedTo(EffectiveAccessDto access, IReadOnlySet<string> functions)
    {
        var grants = access.Grants.Where(g => functions.Contains(g.Capability)).ToList();
        return access with { Grants = grants, Spaces = SpacesOf(grants), Roles = RolesOf(grants) };
    }

    /// <summary>
    ///     Closed to an API/MCP key narrowed to object groups: PBS, customers, audit journal, settings and
    ///     rights, whatever the groups of the key.
    /// </summary>
    public static readonly IReadOnlySet<string> ClosedToNarrowedKey = new HashSet<string>(StringComparer.Ordinal)
    {
        Capabilities.Pbs, Capabilities.PbsOperate, Capabilities.ClientsView, Capabilities.ClientsAccess, Capabilities.ClientsOperate,
        Capabilities.ClientsUpdate, Capabilities.ClientsDeploy, Capabilities.ClientsDestroy, Capabilities.ClientsRegistry, Capabilities.ClientsCatalog,
        Capabilities.AuditRead, Capabilities.SettingsManage, Capabilities.RightsManage, Capabilities.ViewAs
    };

    /// <summary>Scopes closed to a narrowed key, whatever the feature: a customer, a PBS server, a datastore.</summary>
    private static bool ClosedScope(ScopeType scope) => scope is ScopeType.Client or ScopeType.PbsServer or ScopeType.Datastore;

    /// <summary>Object groups of a key, as kept in the database (numbers separated by commas); empty or absent: null ("everywhere I have rights").</summary>
    public static IReadOnlyList<string>? PerimeterOf(string? stored)
    {
        var ids = (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? null : ids;
    }

    /// <summary>Object groups of a key, to keep in the database; none: null.</summary>
    public static string? PerimeterText(IEnumerable<string>? ids) =>
        PerimeterOf(string.Join(',', ids ?? [])) is { } list ? string.Join(',', list.Order(StringComparer.Ordinal)) : null;

    /// <summary>
    ///     Rights of an API/MCP key narrowed to object groups: those of its person on the objects of these groups only (subgroups
    ///     included), never more. An object the person no longer covers is no longer covered by the key; an unknown group gives nothing. PBS,
    ///     customers, audit, settings and rights closed (<see cref="ClosedToNarrowedKey" />). <paramref name="perimeter" /> null: unchanged.
    /// </summary>
    public static IReadOnlyList<AccessGrant> NarrowedTo(IReadOnlyCollection<AccessGrant> grants, IReadOnlyCollection<string>? perimeter,
        IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        if (perimeter is null)
            return grants as IReadOnlyList<AccessGrant> ?? [.. grants];
        var functions = grants.Select(g => g.Capability).Where(f => !ClosedToNarrowedKey.Contains(f)).Distinct(StringComparer.Ordinal).ToList();
        var inside = groups is null ? [] : perimeter.Where(groups.ContainsKey).SelectMany(id => Unfold(functions, groups, id)).ToList();
        return [.. Within(inside, grants).Where(g => !ClosedToNarrowedKey.Contains(g.Capability) && !ClosedScope(g.ScopeType))];
    }

    /// <summary>Narrowed rights (<see cref="NarrowedTo(IReadOnlyCollection{AccessGrant}, IReadOnlyCollection{string}, IReadOnlyDictionary{string, ObjectGroupDto})" />): spaces and roles recomputed.</summary>
    public static EffectiveAccessDto NarrowedTo(EffectiveAccessDto access, IReadOnlyCollection<string>? perimeter, IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        if (perimeter is null)
            return access;
        var grants = NarrowedTo(access.Grants, perimeter, groups);
        return access with { Grants = grants, Spaces = SpacesOf(grants), Roles = RolesOf(grants) };
    }

    /// <summary>Object group a person can give to their key: it exists and the key would have at least one right on it.</summary>
    public static bool PerimeterAllowed(IReadOnlyCollection<AccessGrant> person, string groupId, IReadOnlyDictionary<string, ObjectGroupDto> groups) =>
        groups.ContainsKey(groupId) && NarrowedTo(person, [groupId], groups).Count > 0;

    /// <summary>
    ///     Group offered to a key: the person has at least one feature on the whole group. Otherwise ("Datacenter Labo" for someone who only
    ///     has one VM) the checkbox promised the whole datacenter and the key only kept part of it.
    /// </summary>
    public static bool PerimeterCovered(IReadOnlyCollection<AccessGrant> person, string groupId, IReadOnlyDictionary<string, ObjectGroupDto> groups)
    {
        if (!groups.ContainsKey(groupId))
            return false;
        var functions = person.Select(g => g.Capability).Where(f => !ClosedToNarrowedKey.Contains(f)).Distinct(StringComparer.Ordinal).ToList();
        return functions.Any(f => Unfold([f], groups, groupId).ToList() is { Count: > 0 } targets
                                  && targets.TrueForAll(t => Allows(person, f, t.ScopeType, t.ScopeId, DatacenterOf(t.ScopeType, t.ScopeId))));
    }

    /// <summary>
    ///     Groups of a key changed by an administrator: true if the key does nothing more with <paramref name="after" /> than with
    ///     <paramref name="before" /> (null: everywhere); "everywhere" after groups widens it.
    /// </summary>
    public static bool NarrowsOnly(IReadOnlyCollection<AccessGrant> person, IReadOnlyCollection<string>? before, IReadOnlyCollection<string>? after,
        IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        if (before is null)
            return true;
        if (after is null)
            return false;
        var old = NarrowedTo(person, before, groups);
        return NarrowedTo(person, after, groups).All(g => Allows(old, g.Capability, g.ScopeType, g.ScopeId, DatacenterOf(g.ScopeType, g.ScopeId)));
    }

    /// <summary>
    ///     The only place where the limit of an API/MCP key applies (request, real time, console, scheduled processing, MCP): its features
    ///     (<see cref="LimitedTo" />), then its object groups (<see cref="NarrowedTo(EffectiveAccessDto, IReadOnlyCollection{string}, IReadOnlyDictionary{string, ObjectGroupDto})" />).
    ///     Both null: rights of the person, unchanged.
    /// </summary>
    public static EffectiveAccessDto ForKey(EffectiveAccessDto access, IReadOnlySet<string>? functions, IReadOnlyCollection<string>? perimeter,
        IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        var limited = functions is null ? access : LimitedTo(access, functions);
        return NarrowedTo(limited, perimeter, groups);
    }

    /// <summary>Does the feature apply to this VM (its datacenter, its pool, its VMID)?</summary>
    public static bool AllowsGuest(IEnumerable<AccessGrant> grants, string capability, string datacenterId, int vmId, string? pool) =>
        Allows(grants, capability, ScopeType.Vm, VmScopeId(datacenterId, vmId), datacenterId, pool);

    /// <summary>Features that a template member of a group opens on its VM: seeing it and cloning it.</summary>
    private static readonly string[] _TemplateMemberFunctions = [Capabilities.Infrastructure, Capabilities.VmCreate];

    /// <summary>
    ///     Delete this VM ("Create VMs" on it): never through a template that is a member of a group, open to cloning only;
    ///     the same right on its datacenter, its pool or itself remains valid.
    /// </summary>
    public static bool AllowsGuestDelete(IEnumerable<AccessGrant> grants, string datacenterId, int vmId, string? pool) =>
        AllowsGuest(grants.Where(g => g.ScopeType != ScopeType.Template), Capabilities.VmCreate, datacenterId, vmId, pool);

    /// <summary>
    ///     Bulk button: does the feature apply to at least one of the targeted VMs? Otherwise the API would leave them all out: the button is
    ///     greyed out from the start, with the reason. No VM targeted: no verdict (another reason already greys out the button).
    /// </summary>
    public static bool AllowsAnyGuest(IEnumerable<AccessGrant> grants, string capability, IEnumerable<(string DatacenterId, int VmId, string? Pool)> guests)
    {
        var any = false;
        foreach (var (datacenterId, vmId, pool) in guests)
        {
            any = true;
            if (AllowsGuest(grants, capability, datacenterId, vmId, pool))
                return true;
        }

        return !any;
    }

    /// <summary>Features given on this VM, in catalog order (buttons of the VM page).</summary>
    public static IReadOnlyList<string> FunctionsOnGuest(IReadOnlyCollection<AccessGrant> grants, string datacenterId, int vmId, string? pool) =>
        [.. grants.Select(g => g.Capability).Distinct(StringComparer.Ordinal).Where(f => AllowsGuest(grants, f, datacenterId, vmId, pool)).OrderBy(FunctionCatalog.Rank)];

    /// <summary>"What … has a right to": what a person or a group sees and does, per datacenter, with the reason (<see cref="AccessExplainRules" />).</summary>
    public static AccessExplanationDto Explain(ExplainInput input) => AccessExplainRules.Explain(input);

    /// <summary>Suggestions of the wizard for a chosen VM pool (<see cref="AccessSuggestRules" />).</summary>
    public static SuggestionsDto Suggest(SuggestInput input) => AccessSuggestRules.Suggest(input);
}
