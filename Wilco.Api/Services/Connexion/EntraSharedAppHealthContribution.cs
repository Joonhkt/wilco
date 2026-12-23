using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     "Entra application shared with another installation" check: the redirect addresses read on the "Connect to Entra ID"
///     application (last reading, nothing is asked of Microsoft here) include those of another wilco installation. A
///     "Retry" on one side can then cut off the other. A single item for the whole application, carried by the first block; "Set up" opens
///     the connection window at the label field.
/// </summary>
internal sealed class EntraSharedAppHealthContribution(IEntraAppStateStore store, IPublicAddress publicAddress, IDatacenterRepository datacenters)
    : IHealthContribution
{
    /// <summary>Stable identifier of the item (key of the "Ignore" decisions); never rename it.</summary>
    public const string Check = HealthSolutionRules.EntraAppShared;

    public string Name => Messages.Sante_Check_EntraAppShared;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        var etat = await store.ReadAsync(ct);
        if (etat.ApplicationObjet is null || EntraInstallationRules.OtherInstallations(etat.AdressesAzure, publicAddress.Url) is not { Count: > 0 } autres)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        var liste = string.Join(", ", autres);
        add(new HealthService.AlertId(Check), HealthSeverity.Warning, () => Messages.Sante_Category_Security, () => Messages.Health_EntraAppShared,
            () => string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Health_EntraAppShared_Detail, liste), HealthSolutionRules.EntraTagLink);
    }
}
