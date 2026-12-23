using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Armed actions outside Proxmox (application address, sign-in with Entra ID, client directory, core key):
///     at least one production datacenter armed; without production, all the datacenters; without any
///     datacenter, refused. A
///     test datacenter, armed by default, does not count next to production. Shared rule: the API checks it, the interface uses it to
///     offer the datacenter to arm.
/// </summary>
public static class ProductionArmingRules
{
    /// <summary>Datacenters that count: the production ones, otherwise all (in the order received); the interface offers the first one.</summary>
    public static IReadOnlyList<T> ToArm<T>(IReadOnlyList<T> datacenters, Func<T, DatacenterProtection> protection)
    {
        var production = datacenters.Where(d => protection(d) == DatacenterProtection.Production).ToList();
        return production.Count > 0 ? production : datacenters;
    }

    /// <summary>Does the action pass? At least one production datacenter armed; without production, all datacenters armed.</summary>
    public static bool IsArmed<T>(IReadOnlyList<T> datacenters, Func<T, DatacenterProtection> protection, Func<T, bool> armed)
    {
        if (datacenters.Count == 0)
            return false;
        var production = datacenters.Where(d => protection(d) == DatacenterProtection.Production).ToList();
        return production.Count > 0 ? production.Any(armed) : datacenters.All(armed);
    }
}
