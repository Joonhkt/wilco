using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Link deduced between a datacenter and a PBS datastore: a "pbs" storage of the datacenter matched with a declared server
///     (same host and port, or same fingerprint), with the namespace it writes into ("": root).
/// </summary>
public sealed record PbsLink(string DatacenterId, string ServerId, string Datastore, string Namespace);

/// <summary>
///     What a person reaches in the PBS servers for a function (pure core): "all", a server that is a member of one of their
///     groups (its datastores with it), a member datastore (its namespaces), or the datastores of their whole datacenters (the namespace
///     their storage writes into, and its sub-namespaces). A datastore never opens its server: server settings, jobs, syncs,
///     reboot remain with "all" or the member server. A datacenter link never gives the whole datastore (GC, prune or
///     verification of the whole datastore): another datacenter may write into it in another namespace.
/// </summary>
public sealed class PbsReach
{
    private readonly AccessScope _Scope;
    private readonly IReadOnlyList<AccessGrant> _Grants;
    private readonly IReadOnlyList<PbsLink> _Linked;

    private PbsReach(AccessScope scope, IReadOnlyList<AccessGrant> grants, IReadOnlyList<PbsLink> linked)
    {
        _Scope = scope;
        _Grants = grants;
        _Linked = linked;
    }

    /// <summary>No restriction (function on "all", background processing).</summary>
    public static PbsReach Everything { get; } = new(AccessScope.Everything, [], []);

    /// <summary>
    ///     Scope of <paramref name="function" />: <paramref name="links" /> are all the known datacenter ↔ datastore links, only those
    ///     of the person's whole datacenters are kept.
    /// </summary>
    public static PbsReach Of(IEnumerable<AccessGrant> grants, string function, IEnumerable<PbsLink> links)
    {
        var mine = grants.Where(g => g.Capability == function).ToList();
        var scope = AccessScope.Of(mine, function);
        if (scope.IsEverything)
            return Everything;
        var whole = scope.WholeDatacenters.ToHashSet(StringComparer.Ordinal);
        return new PbsReach(scope, mine, [.. links.Where(l => whole.Contains(l.DatacenterId))]);
    }

    /// <summary>Function on "all".</summary>
    public bool IsEverything => _Scope.IsEverything;

    /// <summary>Nothing at all in any PBS.</summary>
    public bool IsEmpty => !IsEverything && _Linked.Count == 0 && !_Grants.Any(g => g.ScopeType is ScopeType.PbsServer or ScopeType.Datastore);

    /// <summary>The whole server: "all" or the member server (settings, jobs, syncs, reboot, updates, tasks).</summary>
    public bool CoversServer(string serverId) => _Scope.CoversPbs(serverId);

    /// <summary>Something in this server: itself, one of its member datastores, or a datastore of one of its datacenters.</summary>
    public bool TouchesServer(string serverId) =>
        CoversServer(serverId)
        || _Linked.Any(l => l.ServerId == serverId)
        || _Grants.Any(g => g.ScopeType == ScopeType.Datastore && g.ScopeId?.StartsWith(serverId + "/", StringComparison.Ordinal) == true);

    /// <summary>The whole datastore (GC, prune, verification of the whole datastore, new namespace): "all", its server, or itself as member.</summary>
    public bool CoversDatastore(string serverId, string datastore) => _Scope.CoversDatastore(serverId, datastore);

    /// <summary>Something in this datastore: itself, one of its member namespaces, or the namespace of one of its datacenters.</summary>
    public bool TouchesDatastore(string serverId, string datastore) =>
        CoversDatastore(serverId, datastore)
        || _Linked.Any(l => l.ServerId == serverId && l.Datastore == datastore)
        || _Grants.Any(g => g.ScopeType == ScopeType.Datastore
                            && g.ScopeId?.StartsWith(AccessRules.DatastoreScopeId(serverId, datastore) + "/", StringComparison.Ordinal) == true);

    /// <summary>
    ///     This namespace of the datastore (its backups: list, restore, verification, prune, protection): the whole datastore, a
    ///     member namespace that contains it, or the namespace of one of its datacenters (and its sub-namespaces). The root of a datacenter
    ///     link only covers the root.
    /// </summary>
    public bool CoversNamespace(string serverId, string datastore, string? ns)
    {
        var name = PbsNamespace(ns);
        return CoversDatastore(serverId, datastore)
               || (name.Length > 0 && _Scope.CoversDatastore(serverId, datastore, name))
               || _Linked.Any(l => l.ServerId == serverId && l.Datastore == datastore
                                   && (l.Namespace == name || (l.Namespace.Length > 0 && name.StartsWith(l.Namespace + "/", StringComparison.Ordinal))));
    }

    /// <summary>Datastores reached from a server, among those it has (server view, content, search).</summary>
    public IReadOnlyList<string> Datastores(string serverId, IEnumerable<string> stores) =>
        [.. stores.Where(s => TouchesDatastore(serverId, s))];

    /// <summary>Backup groups whose namespace is covered.</summary>
    public IReadOnlyList<PbsGroupDto> Groups(string serverId, string datastore, IEnumerable<PbsGroupDto> groups) =>
        [.. groups.Where(g => CoversNamespace(serverId, datastore, g.Namespace))];

    private static string PbsNamespace(string? ns) => (ns ?? "").Trim().Trim('/');
}
