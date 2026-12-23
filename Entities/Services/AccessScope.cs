using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Scope of a feature for a person (pure core): what it covers among the datacenters, the pools and the VMs. Used to filter
///     the lists (datacenters, dashboard, tasks, health, Ceph, jobs) and to check an operation. <see cref="Everything" />: background
///     processing, or feature given on "all".
/// </summary>
public sealed class AccessScope
{
    private readonly IReadOnlyList<AccessGrant> _Grants;

    private AccessScope(bool everything, IReadOnlyList<AccessGrant> grants)
    {
        IsEverything = everything;
        _Grants = grants;
    }

    /// <summary>No restriction.</summary>
    public static AccessScope Everything { get; } = new(true, []);

    /// <summary>Nothing at all.</summary>
    public static AccessScope Nothing { get; } = new(false, []);

    /// <summary>Feature given on "all" (or no restriction).</summary>
    public bool IsEverything { get; }

    /// <summary>The feature is not given anywhere.</summary>
    public bool IsEmpty => !IsEverything && _Grants.Count == 0;

    /// <summary>Scope of <paramref name="function" /> in these rights.</summary>
    public static AccessScope Of(IEnumerable<AccessGrant> grants, string function)
    {
        var mine = grants.Where(g => g.Capability == function).ToList();
        return mine.Any(g => g.ScopeType == ScopeType.All) ? Everything : new AccessScope(false, mine);
    }

    /// <summary>At least one whole datacenter ("all" included); <paramref name="orNode" />: or a node that is a member of an object group.</summary>
    public bool CoversSomeDatacenter(bool orNode = false) =>
        IsEverything || _Grants.Any(g => g.ScopeType == ScopeType.Datacenter || (orNode && g.ScopeType == ScopeType.Node));

    /// <summary>The whole datacenter (its nodes, storages, health, reports, node tasks): "all" or this datacenter.</summary>
    public bool CoversDatacenter(string datacenterId) =>
        IsEverything || _Grants.Any(g => g.ScopeType == ScopeType.Datacenter && string.Equals(g.ScopeId, datacenterId, StringComparison.Ordinal));

    /// <summary>Something in this datacenter: itself, one of its pools or one of its VMs (the datacenter then appears in the lists).</summary>
    public bool TouchesDatacenter(string datacenterId) =>
        CoversDatacenter(datacenterId) || _Grants.Any(g => string.Equals(AccessRules.DatacenterOf(g.ScopeType, g.ScopeId), datacenterId, StringComparison.Ordinal));

    /// <summary>This pool itself: "all", its whole datacenter, or the given pool (a right on a single VM covers no pool).</summary>
    public bool CoversPool(string datacenterId, string pool) =>
        CoversDatacenter(datacenterId)
        || _Grants.Any(g => g.ScopeType == ScopeType.Pool && string.Equals(g.ScopeId, AccessRules.PoolScopeId(datacenterId, pool), StringComparison.Ordinal));

    /// <summary>This VM: its datacenter, its pool or itself.</summary>
    public bool CoversGuest(string datacenterId, int vmId, string? pool) =>
        IsEverything || AccessRules.AllowsGuest(_Grants, _Grants.Count > 0 ? _Grants[0].Capability : "", datacenterId, vmId, pool);

    /// <summary>Delete this VM: like <see cref="CoversGuest" />, without a template that is a member of a group (open to cloning only).</summary>
    public bool CoversGuestDelete(string datacenterId, int vmId, string? pool) =>
        IsEverything || AccessRules.AllowsGuestDelete(_Grants, datacenterId, vmId, pool);

    /// <summary>This node (object group): "all", its whole datacenter or the member node; never through a VM or a pool.</summary>
    public bool CoversNode(string datacenterId, string node) => Covers(ScopeType.Node, AccessRules.NodeScopeId(datacenterId, node), datacenterId);

    /// <summary>A node of this datacenter given in its own right (object group): the person is a "node member" here.</summary>
    public bool HasNodeIn(string datacenterId) =>
        !IsEverything && _Grants.Any(g => g.ScopeType == ScopeType.Node
                                          && string.Equals(AccessRules.DatacenterOf(g.ScopeType, g.ScopeId), datacenterId, StringComparison.Ordinal));

    /// <summary>This storage (create, move or back up a disk on it): "all", its whole datacenter, or the member storage.</summary>
    public bool CoversStorage(string datacenterId, string storage) =>
        Covers(ScopeType.Storage, AccessRules.StorageScopeId(datacenterId, storage), datacenterId);

    /// <summary>This network (connect a card to it): "all", its whole datacenter, itself or its zone.</summary>
    public bool CoversNetwork(string datacenterId, string zone, string? vnet = null, int? vlan = null) =>
        Covers(ScopeType.Network, AccessRules.NetworkScopeId(datacenterId, zone, vnet, vlan), datacenterId);

    /// <summary>This bridge of a node (and this VLAN): a VNet of the <see cref="AccessRules.LocalNetworkZone" /> zone.</summary>
    public bool CoversBridge(string datacenterId, string bridge, int? vlan = null) => CoversNetwork(datacenterId, AccessRules.LocalNetworkZone, bridge, vlan);

    /// <summary>This ISO (mount it): "all", its whole datacenter, or the member ISO.</summary>
    public bool CoversIso(string datacenterId, string volumeId) => Covers(ScopeType.Iso, AccessRules.IsoScopeId(datacenterId, volumeId), datacenterId);

    /// <summary>This template (clone it): "all", its whole datacenter, the member template, or its pool when the pool is a member.</summary>
    public bool CoversTemplate(string datacenterId, int vmId, string? pool) =>
        Covers(ScopeType.Template, AccessRules.VmScopeId(datacenterId, vmId), datacenterId)
        || (!string.IsNullOrEmpty(pool) && _Grants.Any(g => g.ScopeType == ScopeType.Pool
                                                           && string.Equals(g.ScopeId, AccessRules.PoolScopeId(datacenterId, pool), StringComparison.Ordinal)));

    /// <summary>This PBS server: "all" or the member server.</summary>
    public bool CoversPbs(string pbsId) => Covers(ScopeType.PbsServer, pbsId, null);

    /// <summary>This PBS datastore (and this namespace): "all", its member server, or the member datastore.</summary>
    public bool CoversDatastore(string pbsId, string datastore, string? ns = null) =>
        Covers(ScopeType.Datastore, AccessRules.DatastoreScopeId(pbsId, datastore, ns), null);

    /// <summary>This firewall profile: "all" or the member profile.</summary>
    public bool CoversFirewallProfile(string profileId) => Covers(ScopeType.FirewallProfile, profileId, null);

    /// <summary>This lab environment: "all" or the member environment.</summary>
    public bool CoversLaboEnvironment(string environmentId) => Covers(ScopeType.LaboEnvironment, environmentId, null);

    /// <summary>The feature is only given on objects of this kind (never "all", never a datacenter, a pool or a VM).</summary>
    public bool OnlyOn(ScopeType scopeType) => !IsEverything && _Grants.Count > 0 && _Grants.All(g => g.ScopeType == scopeType);

    /// <summary>Pools of this datacenter given in their own right (creating a VM in a member pool); empty if <see cref="IsEverything" />.</summary>
    public IReadOnlyList<string> Pools(string datacenterId)
    {
        var prefix = datacenterId + "/";
        return [.. _Grants.Where(g => g.ScopeType == ScopeType.Pool && g.ScopeId is not null && g.ScopeId.StartsWith(prefix, StringComparison.Ordinal))
            .Select(g => g.ScopeId![prefix.Length..]).Distinct(StringComparer.Ordinal)];
    }

    private bool Covers(ScopeType scopeType, string scopeId, string? datacenterId) =>
        IsEverything || (_Grants.Count > 0 && AccessRules.Allows(_Grants, _Grants[0].Capability, scopeType, scopeId, datacenterId));

    /// <summary>Datacenters where the feature applies to something (for a restricted person; empty if <see cref="IsEverything" />).</summary>
    public IReadOnlyList<string> Datacenters =>
        [.. _Grants.Select(g => AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>Datacenters covered in full (empty if <see cref="IsEverything" />).</summary>
    public IReadOnlyList<string> WholeDatacenters =>
        [.. _Grants.Where(g => g.ScopeType == ScopeType.Datacenter && g.ScopeId is not null).Select(g => g.ScopeId!).Distinct(StringComparer.Ordinal)];

    /// <summary>Keeps the VMs within the scope.</summary>
    public IReadOnlyList<GuestSummary> Filter(IEnumerable<GuestSummary> guests) =>
        IsEverything ? [.. guests] : [.. guests.Where(g => CoversGuest(g.DatacenterId, g.VmId, g.Pool))];
}
