using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Lab per datacenter (pure core): the environment follows the datacenter where it runs. "Use the lab" given on "all" or on
///     the lab holds everywhere; given by an object group, it holds on the member datacenter (or on the member environment). The administration
///     of the lab stays with "all" (<see cref="Capabilities.Administration" />).
/// </summary>
public static class LaboAccessRules
{
    /// <summary>"Use the lab" without limit: given on "all" or on the lab.</summary>
    public static bool Unrestricted(IEnumerable<AccessGrant> grants) =>
        grants.Any(g => g.Capability == Capabilities.LaboUse && g.ScopeType is ScopeType.All or ScopeType.Labo);

    /// <summary>Can create and use the lab of this datacenter: without limit, or whole datacenter member.</summary>
    public static bool CanUse(IReadOnlyCollection<AccessGrant> grants, string datacenterId) =>
        Unrestricted(grants) || AccessScope.Of(grants, Capabilities.LaboUse).CoversDatacenter(datacenterId);

    /// <summary>Sees and acts on this environment: without limit, whole datacenter member, or the environment itself member.</summary>
    public static bool CanSee(IReadOnlyCollection<AccessGrant> grants, string datacenterId, string environmentId) =>
        CanUse(grants, datacenterId) || AccessScope.Of(grants, Capabilities.LaboUse).CoversLaboEnvironment(environmentId);
}
