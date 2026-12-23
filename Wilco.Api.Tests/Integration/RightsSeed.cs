using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Starting situation of a test: an assignment set up in the database, without going through the API. Granting admin
///     through the API waits for another admin as soon as there is one: a test that wants several admins installs them here.
/// </summary>
internal static class RightsSeed
{
    /// <summary>Assignment on everything added, cached rights read again; its identifier.</summary>
    public static async Task<long> GrantAsync(IServiceProvider services, PrincipalType type, string principalId, string profile)
    {
        var row = new RoleAssignmentRow
        {
            PrincipalType = type, PrincipalId = principalId, Profile = profile, ScopeType = ScopeType.All, CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test"
        };
        await using (var db = await services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.RoleAssignments.Add(row);
            await db.SaveChangesAsync();
        }

        services.GetRequiredService<IAccessResolver>().Invalidate();
        return row.Id;
    }
}
