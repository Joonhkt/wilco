using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     A person known to wilco: their source, original identifier (Entra oid, LDAP key, local account identifier), login (UPN or
///     identifier), whether their account is active, the wilco groups they are a member of and the identifier under which their direct rights
///     are given.
/// </summary>
internal sealed record ProxmoxPerson(ProxmoxPersonKind Kind, string ExternalId, string Login, bool Active, IReadOnlyList<string> GroupIds, string? DirectPrincipalId)
{
    /// <summary>
    ///     Is this right theirs: given to one of their groups, or to them? Blocked is also found under the bare identifier of a local account, the one
    ///     the rights are saved with; any other right given straight to a local account makes no Proxmox account (said in the release notes).
    /// </summary>
    public bool Holds(AssignmentDto right) => right.PrincipalType == PrincipalType.Group
        ? GroupIds.Contains(right.PrincipalId, StringComparer.Ordinal)
        : DirectPrincipalId is { } direct && (right.PrincipalId == direct || (right.Profile == Profiles.Bloque && right.PrincipalId == AccountRules.LocalId(direct)));
}

/// <summary>
///     What the core reads to place a person's rights on Proxmox: object groups (built-in groups included), preparation roles
///     per profile group (<see cref="IdentityPrepGroup.AclRole" />), clients (pool of each code), datacenter of each lab environment,
///     and lab pool.
/// </summary>
internal sealed record ProxmoxReach(
    IReadOnlyDictionary<string, ObjectGroupDto>? Groups = null,
    IReadOnlyDictionary<string, IdentityPrepGroup>? Roles = null,
    IReadOnlyList<ProxmoxWishBuilder.ClientAccount>? Clients = null,
    IReadOnlyDictionary<string, string>? LaboEnvironments = null,
    string LaboPool = ClientRules.LaboPool,
    IReadOnlyDictionary<string, string>? GroupNames = null)
{
    public static ProxmoxReach None { get; } = new();
}

/// <summary>
///     What wilco wants on a datacenter (pure core, tested): for each person, the strongest profile of their rights (direct and through their
///     groups) that cover this whole datacenter: "all", this datacenter, or an object group (built-in group "dc:…", nested groups
///     expanded) that contains it entirely. Blocked wins. A fine-grained scope (client, pool, VM, lab, group without a whole datacenter) never
///     gives the profile group, whose ACL is on /: without a right on the whole datacenter, the person goes into <c>wilco-portee</c> and gets
///     the role of their profile on their own objects of this datacenter only (<see cref="ProxmoxIdentityWish.Acls" />). With a right on the whole
///     datacenter, the person keeps the group of this profile AND gets the fine-grained ACLs of each stronger right on a part of the datacenter
///     (object
///     group, pool, VM, client, lab), otherwise wilco would allow an action that Proxmox refuses.
/// </summary>
internal static class ProxmoxWishBuilder
{
    /// <summary>
    ///     Rights given on object groups brought back to what Proxmox identities understand: an assignment on a group becomes an
    ///     assignment of the same role on each of its datacenters, pools, VMs and clients (nested groups included); the rest (node, storage,
    ///     network) gives no Proxmox profile. Blocked wins whatever its scope. Without groups: the assignments as they are.
    /// </summary>
    public static IReadOnlyList<AssignmentDto> Legacy(IReadOnlyCollection<AssignmentDto> assignments, IReadOnlyDictionary<string, ObjectGroupDto>? groups)
    {
        if (!assignments.Any(a => a.ScopeType == ScopeType.Group))
            return [.. assignments];
        var legacy = new List<AssignmentDto>();
        foreach (var assignment in assignments)
        {
            if (assignment.ScopeType != ScopeType.Group || assignment.Profile == Profiles.Bloque)
            {
                legacy.Add(assignment);
                continue;
            }

            if (assignment.ScopeId is null || groups is null || !groups.ContainsKey(assignment.ScopeId))
                continue;
            foreach (var member in ObjectGroupRules.Expand(groups, assignment.ScopeId))
            {
                ScopeType? scope = member.Type switch
                {
                    ObjectMemberType.Datacenter => ScopeType.Datacenter,
                    ObjectMemberType.Pool => ScopeType.Pool,
                    ObjectMemberType.Vm => ScopeType.Vm,
                    ObjectMemberType.Client => ScopeType.Client,
                    _ => null
                };
                if (scope is { } s)
                    legacy.Add(assignment with { ScopeType = s, ScopeId = member.Id, ScopeLabel = member.Label ?? member.Id });
            }
        }

        return legacy;
    }

    public static IReadOnlyList<ProxmoxIdentityWish> Build(IEnumerable<ProxmoxPerson> people, IReadOnlyCollection<AssignmentDto> assignments, string datacenterId) =>
        Build(people, assignments, datacenterId, ProxmoxReach.None);

    public static IReadOnlyList<ProxmoxIdentityWish> Build(IEnumerable<ProxmoxPerson> people, IReadOnlyCollection<AssignmentDto> assignments, string datacenterId,
        ProxmoxReach reach)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(reach);
        var wishes = new List<ProxmoxIdentityWish>();
        foreach (var person in people)
        {
            var own = assignments.Where(person.Holds).ToList();
            var profile = own.Any(a => a.Profile == Profiles.Bloque)
                ? Profiles.Bloque
                : own.Where(a => Covers(a, datacenterId, reach)).Select(a => a.Profile).OrderBy(Rank).ThenBy(p => p, StringComparer.Ordinal).FirstOrDefault();
            var acls = profile switch
            {
                null => FineAcls(own, datacenterId, reach),
                Profiles.Bloque => [],
                _ => FineAcls(own.Where(a => !Covers(a, datacenterId, reach) && Rank(a.Profile) < Rank(profile)), datacenterId, reach)
            };
            wishes.Add(new ProxmoxIdentityWish(person.Kind, person.ExternalId, person.Login, profile, person.Active, person.DirectPrincipalId,
                Acls: acls.Count == 0 ? null : acls, Group: profile is null ? null : reach.GroupNames?.GetValueOrDefault(profile)));
        }

        return wishes;
    }

    /// <summary>A client as provisioning reads it: code (stable identifier), datacenter, Proxmox pool, active.</summary>
    public sealed record ClientAccount(string Code, string DatacenterId, string Pool, bool Active);

    /// <summary>
    ///     Client accounts wanted on a datacenter ("one per client infrastructure"): one per client of THIS datacenter, active as long as
    ///     the client is and the portal allows at least one action (<paramref name="portal" />); otherwise no wish, and the pass removes the
    ///     remaining accounts (nobody claims them any more).
    /// </summary>
    public static IReadOnlyList<ProxmoxIdentityWish> Clients(IEnumerable<ClientAccount> clients, string datacenterId, bool portal)
    {
        ArgumentNullException.ThrowIfNull(clients);
        return portal
            ? [.. clients.Where(c => string.Equals(c.DatacenterId, datacenterId, StringComparison.Ordinal)).OrderBy(c => c.Code, StringComparer.Ordinal)
                .Select(c => new ProxmoxIdentityWish(ProxmoxPersonKind.Client, ProxmoxIdentityRules.ClientExternalId(c.Code), c.Code, null, c.Active, null, c.Pool))]
            : [];
    }

    /// <summary>What the "Identities" block shows of a person: login, scope of the retained right ("all" or "datacenter"), principal.</summary>
    public sealed record PersonInfo(string Login, string Scope, string? Principal = null);

    /// <summary>Login and scope of each person, by original identifier (the one carried by the comment of their Proxmox account).</summary>
    public static IReadOnlyDictionary<string, PersonInfo> People(IEnumerable<ProxmoxPerson> people, IReadOnlyCollection<AssignmentDto> assignments)
    {
        var infos = new Dictionary<string, PersonInfo>(StringComparer.Ordinal);
        foreach (var person in people)
        {
            var own = assignments.Where(person.Holds).ToList();
            var scope = own.Any(a => a.ScopeType == ScopeType.All) ? "all" : "datacenter";
            infos[person.ExternalId] = new PersonInfo(person.Login, scope, person.DirectPrincipalId);
        }

        return infos;
    }

    /// <summary>Does the right cover this whole datacenter? A pool, a VM, a client, the lab or a group without this whole datacenter: no.</summary>
    internal static bool Covers(AssignmentDto assignment, string datacenterId, ProxmoxReach reach) => assignment.ScopeType switch
    {
        ScopeType.All => true,
        ScopeType.Datacenter => string.Equals(assignment.ScopeId, datacenterId, StringComparison.Ordinal),
        ScopeType.Group => assignment.ScopeId is { } groupId && GroupHoldsDatacenter(groupId, datacenterId, reach),
        _ => false
    };

    /// <summary>
    ///     ACLs of a person without a right on this whole datacenter: for each right, the role of their profile on exactly the objects of THIS
    ///     datacenter it covers: pool, VM (template, Docker host), client (its pool), storage, network (zone, VNet, bridge), ISO (its storage),
    ///     node; lab and lab environment: lab pool, lab role of the profile. Nothing for PBS, firewall profiles or another datacenter.
    ///     A profile without role (no Proxmox right) sets nothing. Storage and network: the reduced role <c>wilco-ressources</c>
    ///     (use, not administer) instead of the profile role, as soon as the profile writes there; a profile that only reads there keeps its role.
    /// </summary>
    internal static IReadOnlyList<ProxmoxAclWish> FineAcls(IEnumerable<AssignmentDto> assignments, string datacenterId, ProxmoxReach reach)
    {
        var acls = new HashSet<ProxmoxAclWish>();
        foreach (var assignment in assignments)
        {
            var (main, labo, privileges) = RolesOf(assignment.Profile, reach);
            foreach (var (path, isLabo) in Paths(assignment, datacenterId, reach))
                if ((isLabo ? labo : main) is { } profileRole
                    && (!isLabo && WritesResources(path, privileges) ? ProxmoxIdentityRules.ResourcesRole : profileRole) is var role
                    && ProxmoxIdentityRules.IsPersonAcl(path, role))
                    acls.Add(new ProxmoxAclWish(path, role));
        }

        return [.. acls.OrderBy(a => a.Path, StringComparer.Ordinal).ThenBy(a => a.Role, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Does the profile write on this storage or network (unknown privileges: yes, the reduced role is the narrowest)? Storage:
    ///     <c>Datastore.AllocateSpace</c>, <c>AllocateTemplate</c> or <c>Allocate</c>; network: <c>SDN.Use</c> or <c>SDN.Allocate</c>. Other path: no.
    /// </summary>
    internal static bool WritesResources(string path, IReadOnlyList<string>? privileges)
    {
        if (!ProxmoxIdentityRules.IsResourcePath(path))
            return false;
        if (privileges is null)
            return true;
        return path.StartsWith("/sdn/", StringComparison.Ordinal)
            ? privileges.Any(p => p is "SDN.Use" or "SDN.Allocate")
            : privileges.Any(p => p is "Datastore.AllocateSpace" or "Datastore.AllocateTemplate" or "Datastore.Allocate");
    }

    // Roles of a profile: those of the preparation (same source as "See the preparation"); without it, the role with the same name as the group.
    private static (string? Main, string? Labo, IReadOnlyList<string>? Privileges) RolesOf(string profile, ProxmoxReach reach)
    {
        if (IdentityPrep.GroupFor(profile, reach.GroupNames) is not { } group || group == ProxmoxIdentityRules.ResourcesRole)
            return (null, null, null);
        if (reach.Roles is null)
            return (group, group + "-labo", null);
        return reach.Roles.TryGetValue(group, out var prep) ? (prep.AclRole, prep.LaboAclRole, prep.Privileges) : (null, null, null);
    }

    private static IEnumerable<(string Path, bool Labo)> Paths(AssignmentDto assignment, string datacenterId, ProxmoxReach reach)
    {
        switch (assignment.ScopeType)
        {
            case ScopeType.Pool or ScopeType.Vm when Local(assignment.ScopeId, datacenterId) is { } rest:
                yield return (assignment.ScopeType == ScopeType.Pool ? "/pool/" + rest : "/vms/" + rest, false);
                break;
            case ScopeType.Client when ClientPool(assignment.ScopeId, datacenterId, reach) is { } pool:
                yield return (pool, false);
                break;
            case ScopeType.Labo:
                yield return ("/pool/" + reach.LaboPool, true);
                break;
            case ScopeType.Group when assignment.ScopeId is { } groupId && reach.Groups is not null:
                foreach (var member in ObjectGroupRules.Expand(reach.Groups, groupId))
                foreach (var path in MemberPaths(member, datacenterId, reach))
                    yield return path;
                break;
        }
    }

    private static IEnumerable<(string Path, bool Labo)> MemberPaths(ObjectGroupMemberDto member, string datacenterId, ProxmoxReach reach)
    {
        switch (member.Type)
        {
            case ObjectMemberType.Client when ClientPool(member.Id, datacenterId, reach) is { } pool:
                yield return (pool, false);
                yield break;
            case ObjectMemberType.LaboEnvironment when reach.LaboEnvironments?.GetValueOrDefault(member.Id) == datacenterId:
                yield return ("/pool/" + reach.LaboPool, true);
                yield break;
        }

        if (ObjectGroupRules.DatacenterOf(member) != datacenterId || Local(member.Id, datacenterId) is not { } rest)
            yield break;
        var all = rest == ObjectGroupRules.Wildcard;
        switch (member.Type)
        {
            case ObjectMemberType.Pool:
                yield return ("/pool/" + rest, false);
                break;
            case ObjectMemberType.Vm or ObjectMemberType.Template or ObjectMemberType.DockerHost:
                yield return ("/vms/" + rest, false);
                break;
            case ObjectMemberType.Storage:
                yield return (all ? "/storage" : "/storage/" + rest, false);
                break;
            case ObjectMemberType.Iso:
                // "stockage:iso/fichier": Proxmox has no per-file ACL, that of the storage.
                yield return (all ? "/storage" : "/storage/" + rest.Split(':', 2)[0], false);
                break;
            case ObjectMemberType.Network:
                yield return (all ? "/sdn/zones" : "/sdn/zones/" + rest, false);
                break;
            case ObjectMemberType.Node:
                yield return ("/nodes/" + rest, false);
                break;
        }
    }

    // "dc/rest" → "rest" if the datacenter is this one.
    private static string? Local(string? scopeId, string datacenterId) =>
        scopeId is not null && scopeId.Length > datacenterId.Length + 1 && scopeId.StartsWith(datacenterId + "/", StringComparison.Ordinal)
            ? scopeId[(datacenterId.Length + 1)..]
            : null;

    // Pool of a client of this datacenter (registry), never the lab one.
    private static string? ClientPool(string? code, string datacenterId, ProxmoxReach reach) =>
        reach.Clients?.FirstOrDefault(c => c.Code == code && c.DatacenterId == datacenterId) is { } client ? ProxmoxIdentityRules.ClientPoolPath(client.Pool) : null;

    private static bool GroupHoldsDatacenter(string groupId, string datacenterId, ProxmoxReach reach)
    {
        // Built-in group ("dc:lyon"): the whole datacenter, even without the list of groups.
        if (ObjectGroupRules.BuiltInDatacenter(groupId) is { } builtIn)
            return string.Equals(builtIn, datacenterId, StringComparison.Ordinal);
        return reach.Groups is not null && ObjectGroupRules.Expand(reach.Groups, groupId)
            .Any(m => m.Type == ObjectMemberType.Datacenter && string.Equals(m.Id, datacenterId, StringComparison.Ordinal));
    }

    // From the strongest to the weakest when a person accumulates profiles: a single Proxmox group per person.
    // A custom role comes after the built-in profiles.
    private static readonly string[] _Strength =
    [
        Profiles.AdminInfra, Profiles.OperateurInfra, Profiles.OperateurClient, Profiles.SupportClient, Profiles.Developpeur,
        Profiles.LectureInfra, Profiles.Direction
    ];

    private static int Rank(string profile)
    {
        var index = Array.IndexOf(_Strength, profile);
        return index < 0 ? int.MaxValue : index;
    }
}
