using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Known names masked before sending to the AI, even if absent from the alert labels: nodes, VMs, pools and datacenters from the last
///     inventory read (no call to Proxmox), clients of the registry.
/// </summary>
public interface IAiKnownNames
{
    Task<IReadOnlyList<string>> GetAsync(CancellationToken ct);
}

internal sealed class AiKnownNames(IInventoryService inventory, IClientRegistry clients, ILogger<AiKnownNames> logger) : IAiKnownNames
{
    public async Task<IReadOnlyList<string>> GetAsync(CancellationToken ct)
    {
        var names = new List<string>(inventory.CachedNames());
        try
        {
            names.AddRange((await clients.GetAllAsync(ct)).SelectMany(c => new[] { c.Code, c.Name }));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreadable registry: the names from the inventory and the labels stay masked.
            logger.LogDebug(ex, "IA : noms des clients illisibles");
        }

        return AiExplainRules.KnownNames(names);
    }
}
