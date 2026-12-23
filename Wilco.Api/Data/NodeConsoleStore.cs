using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Address of the hardware console (iDRAC, iLO…) of each node, entered on its page (requests already validated by the caller).</summary>
public interface INodeConsoleStore
{
    /// <summary>Address of the node's console, null if none is entered.</summary>
    Task<string?> GetAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>Saves the address; null or empty: the address is removed.</summary>
    Task SetAsync(string datacenterId, string node, string? url, string by, CancellationToken ct);
}

internal sealed class NodeConsoleStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : INodeConsoleStore
{
    public async Task<string?> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // The saved management card serves as console; the old address entered separately remains as a fallback.
        if (await db.NodeManagementCards.AsNoTracking().Where(c => c.DatacenterId == datacenterId && c.Node == node)
                .Select(c => new { c.Kind, c.Address }).FirstOrDefaultAsync(ct) is { } card
            && NodeHardwareRules.ConsoleUrl(card.Kind, card.Address) is { } url)
            return url;
        return await db.NodeConsoles.AsNoTracking().Where(x => x.EndpointId == datacenterId && x.Node == node).Select(x => x.Url).FirstOrDefaultAsync(ct);
    }

    public async Task SetAsync(string datacenterId, string node, string? url, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NodeConsoles.FindAsync([datacenterId, node], ct);
        if (string.IsNullOrWhiteSpace(url))
        {
            if (row is not null)
                db.NodeConsoles.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new NodeConsoleRow { EndpointId = datacenterId, Node = node, Url = "" };
                db.NodeConsoles.Add(row);
            }

            row.Url = url.Trim();
            row.UpdatedAt = time.GetUtcNow();
            row.UpdatedBy = by;
        }

        await db.SaveChangesAsync(ct);
    }
}
