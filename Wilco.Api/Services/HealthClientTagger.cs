using Entities.Models;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Client badge in Health: attaches each item that targets a VM of a client (client pool on its
///     datacenter, inventory kept in cache) to that client. An unreadable registry or inventory leaves the report as is.
/// </summary>
public interface IHealthClientTagger
{
    Task<HealthReportDto> TagAsync(HealthReportDto report, CancellationToken ct);
}

internal sealed class HealthClientTagger(IClientRegistry registry, IInventoryService inventory, ILogger<HealthClientTagger> logger) : IHealthClientTagger
{
    public async Task<HealthReportDto> TagAsync(HealthReportDto report, CancellationToken ct)
    {
        IReadOnlyList<ClientDto> registered;
        try
        {
            registered = await registry.GetAllAsync(ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Clients des points de la Santé illisibles : {Message}", ex.Message);
            return report;
        }

        var clients = registered.Where(c => !c.IsDestroyed && c.Pool.Length > 0).ToList();
        var map = new Dictionary<(string DatacenterId, int VmId), HealthClientRef>();
        foreach (var group in clients.GroupBy(c => c.DatacenterId, StringComparer.Ordinal))
        {
            // An unreachable or withdrawn datacenter does not deprive the others of their badges (it is when one goes down that Health gets read).
            IReadOnlyList<GuestSummary> guests;
            try
            {
                guests = await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(group.Key, ct), ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("VM des clients du datacenter {Datacenter} illisibles pour la Santé : {Message}", group.Key, ex.Message);
                continue;
            }

            var pools = group.GroupBy(c => c.Pool, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var guest in guests.Where(g => g.Pool is not null && pools.ContainsKey(g.Pool)))
                map[(group.Key, guest.VmId)] = new HealthClientRef(pools[guest.Pool!].Code, pools[guest.Pool!].Name);
        }

        return HealthClientRules.Tag(report, map);
    }
}
