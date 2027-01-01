using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Sole check of the armed actions outside Proxmox (application address, Entra ID, client directory, core key).</summary>
internal static class ProductionArming
{
    /// <summary>Is the person armed on production (<see cref="ProductionArmingRules" />)?</summary>
    public static async Task<bool> IsArmedOnProductionAsync(this IArmingService arming, IDatacenterRepository datacenters, string userId, CancellationToken ct) =>
        ProductionArmingRules.IsArmed(await datacenters.GetAllAsync(ct), d => d.Protection, d => arming.IsArmed(userId, d));

    /// <summary>
    ///     Write kept in the application that the screen does not arm (connection, schedule, notifications of a production): a person signed in does
    ///     it, an API key only once a person has armed it there.
    /// </summary>
    public static void RequireForKey(this IArmingService arming, AppUser user, DatacenterRecord datacenter)
    {
        if (user.TokenId is not null && !arming.IsArmed(user.ArmingId, datacenter))
            throw ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
    }

    /// <summary>
    ///     The same for stopping a job: a finished job, one without a known datacenter, or one the key started and that still carries its arming, stops
    ///     as is.
    /// </summary>
    public static async Task RequireForKeyAsync(this IArmingService arming, AppUser user, JobDto job, IEndpointResolver endpoints, CancellationToken ct)
    {
        if (!job.IsFinished && await endpoints.FindAsync(job.DatacenterId, ct) is { } record && arming.JobArmedUntil(job.Id, user.ArmingId, record) is null)
            arming.RequireForKey(user, record);
    }

    /// <summary>The same for what every datacenter shares (maintenance key, team keys): armed on a production, if there is one.</summary>
    public static async Task RequireOnProductionForKeyAsync(this IArmingService arming, AppUser user, IDatacenterRepository datacenters, CancellationToken ct)
    {
        if (user.TokenId is null)
            return;
        var production = (await datacenters.GetAllAsync(ct)).Where(d => d.Protection == DatacenterProtection.Production).ToList();
        if (production.Count > 0 && !production.Any(d => arming.IsArmed(user.ArmingId, d)))
            arming.RequireForKey(user, production[0]);
    }
}
