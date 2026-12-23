using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Display size of each person: their choice in My account, otherwise medium (90%). Stored like the position of the grouped
///     bar: one row per person, removed when they go back to medium.
/// </summary>
public interface IDisplayScaleService
{
    /// <summary>The person's size: their choice, the default one and the one applied.</summary>
    Task<MyDisplayScaleDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the person's choice; null or empty: back to medium.</summary>
    Task<MyDisplayScaleDto> SetAsync(AppUser user, string? scale, CancellationToken ct);
}

internal sealed class DisplayScaleService(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IDisplayScaleService
{
    public async Task<MyDisplayScaleDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserDisplayScales.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == user.Id, ct);
        return Describe(DisplayScales.Normalize(row?.Scale));
    }

    public async Task<MyDisplayScaleDto> SetAsync(AppUser user, string? scale, CancellationToken ct)
    {
        var chosen = string.IsNullOrWhiteSpace(scale)
            ? null
            : DisplayScales.Normalize(scale) ?? throw ApiException.Validation(Messages.Error_DisplayScale_Unknown);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserDisplayScales.FindAsync([user.Id], ct);
        if (chosen is null)
        {
            if (row is not null)
                db.UserDisplayScales.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserDisplayScaleRow { OwnerId = user.Id, Scale = chosen };
                db.UserDisplayScales.Add(row);
            }

            row.Scale = chosen;
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Describe(chosen);
    }

    private static MyDisplayScaleDto Describe(string? chosen) =>
        new() { Chosen = chosen, Default = DisplayScales.Medium, Effective = DisplayScales.Effective(chosen) };
}
