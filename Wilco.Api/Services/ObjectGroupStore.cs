using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Object groups as read by the rights computation: those of the database, plus the default group of each datacenter
///     ("Datacenter Paris", computed, never saved). Read by the rights computation (session, API/MCP key, hubs, "Test an account") and
///     by the Permissions › Objects page.
/// </summary>
internal static class ObjectGroupStore
{
    /// <summary>All groups, identifier → group; a database without group or datacenter: empty.</summary>
    internal static async Task<Dictionary<string, ObjectGroupDto>> LoadAsync(IDbContextFactory<WilcoDbContext> contexts, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await LoadAsync(db, ct);
    }

    /// <summary>Same reading, in the caller's context (and transaction).</summary>
    internal static async Task<Dictionary<string, ObjectGroupDto>> LoadAsync(WilcoDbContext db, CancellationToken ct)
    {
        var rows = await db.ObjectGroups.AsNoTracking().ToListAsync(ct);
        var members = (await db.ObjectGroupMembers.AsNoTracking().ToListAsync(ct)).ToLookup(m => m.GroupId, StringComparer.Ordinal);
        var datacenters = await db.Endpoints.AsNoTracking().Where(e => e.Kind == EndpointKind.Pve).Select(e => new { e.Id, e.Name }).ToListAsync(ct);
        var groups = new Dictionary<string, ObjectGroupDto>(StringComparer.Ordinal);
        foreach (var dc in datacenters)
        {
            var id = ObjectGroupRules.BuiltInId(dc.Id);
            groups[id] = ObjectGroupRules.ForDatacenter(id, dc.Id, BuiltInName(dc.Name));
        }

        foreach (var row in rows)
            groups[row.Id] = new ObjectGroupDto
            {
                Id = row.Id, Name = row.Name, Description = row.Description,
                Members = [.. members[row.Id].Select(m => new ObjectGroupMemberDto { Type = m.Type, Id = m.MemberId, Label = m.Label })]
            };
        return groups;
    }

    /// <summary>Name of the default group of a datacenter: "Datacenter Paris".</summary>
    internal static string BuiltInName(string datacenterName) => F(Messages.ObjectGroups_BuiltInName, datacenterName);
}

/// <summary>
///     Object groups of the database for "What can … access": the same as those of the rights computation, default groups included.
/// </summary>
internal sealed class ObjectGroupSource(IDbContextFactory<WilcoDbContext> contexts) : IObjectGroupSource
{
    public async Task<IReadOnlyDictionary<string, ObjectGroupDto>> GetAllAsync(CancellationToken ct) => await ObjectGroupStore.LoadAsync(contexts, ct);
}
