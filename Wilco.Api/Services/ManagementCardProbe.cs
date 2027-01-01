using Wilco.Connecteur.Bmc;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Power reading of each registered management card of a datacenter, for Health.</summary>
internal interface IManagementCardProbe
{
    /// <summary>
    ///     One reading per card (except the nodes of <paramref name="skip" />), in parallel, without keeping or writing anything; each node with
    ///     its reading error, or null if it answers. No card: empty list.
    /// </summary>
    Task<IReadOnlyList<(string Node, string? Error)>> ProbeAsync(DatacenterRecord datacenter, ISet<string> skip, CancellationToken ct);
}

internal sealed class ManagementCardProbe(NodeFirmwareSteps cards, IIpmiClient ipmi, ILogger<ManagementCardProbe> logger) : IManagementCardProbe
{
    public async Task<IReadOnlyList<(string Node, string? Error)>> ProbeAsync(DatacenterRecord datacenter, ISet<string> skip, CancellationToken ct)
    {
        var rows = await cards.CardsAsync(datacenter.Id, ct);
        return await BoundedParallel.MapAsync(rows.Where(c => !skip.Contains(c.Node)), 8, async card =>
        {
            try
            {
                if (card.Kind == ManagementCardKind.Ipmi)
                    await ipmi.PowerAsync(cards.IpmiTarget(datacenter, card), ct);
                else
                    await cards.ReadAsync(cards.Target(datacenter, card, remember: false, noteChange: true), withInventory: false, ct);
                return (card.Node, (string?)null);
            }
            catch (RedfishException ex) when (ex.CertificateChanged)
            {
                // Other certificate, noted by the reading: the "IPMI certificate changed" item (and its action) says so, not "unreachable".
                logger.LogInformation("Santé de {Datacenter} : certificat de la carte de gestion de {Node} changé", datacenter.Name, card.Node);
                return (card.Node, (string?)null);
            }
            catch (Exception ex) when (ex is RedfishException or IpmiException or Exceptions.ApiException)
            {
                logger.LogInformation("Santé de {Datacenter} : carte de gestion de {Node} illisible ({Message})", datacenter.Name, card.Node, ex.Message);
                return (card.Node, ex.Message);
            }
        }, ct);
    }
}
