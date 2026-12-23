using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Sole check of the armed actions outside Proxmox (application address, Entra ID, client directory, core key).</summary>
internal static class ProductionArming
{
    /// <summary>Is the person armed on production (<see cref="ProductionArmingRules" />)?</summary>
    public static async Task<bool> IsArmedOnProductionAsync(this IArmingService arming, IDatacenterRepository datacenters, string userId, CancellationToken ct) =>
        ProductionArmingRules.IsArmed(await datacenters.GetAllAsync(ct), d => d.Protection, d => arming.IsArmed(userId, d));
}
