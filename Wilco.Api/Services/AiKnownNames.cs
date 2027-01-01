using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Known names masked before sending to the AI, even if absent from the alert labels: nodes, VMs, pools and datacenters from the last
///     inventory read (no call to Proxmox), clients of the registry.
/// </summary>
public interface IAiKnownNames
{
    /// <summary>The names; <see cref="ApiException" /> if the registry cannot be read (nothing must then be sent).</summary>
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
            // Unreadable registry: the names of the clients could not be masked, nothing leaves.
            logger.LogWarning(ex, "IA : noms des clients illisibles, rien n'est envoyé");
            throw ApiException.InvalidState(Messages.Ai_NamesUnreadable);
        }

        return AiExplainRules.KnownNames(names);
    }
}
