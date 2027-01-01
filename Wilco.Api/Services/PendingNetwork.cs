using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Network changes waiting on a node, read before anything that restarts it or shuts it down (<see cref="PendingNetworkRules" />).</summary>
internal static class PendingNetwork
{
    /// <summary>True or false as Proxmox says it; null with the reason when it does not answer.</summary>
    public static async Task<(bool? Pending, string? Error)> ReadAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return (NetworkAlignmentService.HasPendingChanges(await reader.GetEnvelopeAsync($"nodes/{Uri.EscapeDataString(node)}/network", ct)), null);
        }
        catch (ApiException ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>Why this node must not be restarted or shut down now; null: nothing waits on it.</summary>
    public static async Task<string?> RefusalAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        var (pending, error) = await ReadAsync(reader, node, ct);
        return PendingNetworkRules.Refusal(node, pending, error);
    }

    /// <summary>The same for several nodes read together: every refusal, in the order of the nodes; null: none.</summary>
    public static async Task<string?> RefusalAsync(ProxmoxClient reader, IEnumerable<string> nodes, CancellationToken ct)
    {
        var refusals = (await Task.WhenAll(nodes.Select(n => RefusalAsync(reader, n, ct)))).OfType<string>().ToList();
        return refusals.Count > 0 ? string.Join(" ", refusals) : null;
    }
}
