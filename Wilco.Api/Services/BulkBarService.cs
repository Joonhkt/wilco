using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Position of each person's bulk action bar: their choice in My account, otherwise that of Settings ›
///     Interface, otherwise at the bottom. Stored like the language: one row per person, removed when it returns to the default.
/// </summary>
public interface IBulkBarService
{
    /// <summary>The person's position: their choice, that of the Settings and the one retained.</summary>
    Task<MyBulkBarDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the person's choice; null or empty: back to the position of the Settings.</summary>
    Task<MyBulkBarDto> SetAsync(AppUser user, string? position, CancellationToken ct);
}

internal sealed class BulkBarService(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, TimeProvider time) : IBulkBarService
{
    public async Task<MyBulkBarDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserBulkBars.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == user.Id, ct);
        return Describe(BulkBarPositions.Normalize(row?.Position));
    }

    public async Task<MyBulkBarDto> SetAsync(AppUser user, string? position, CancellationToken ct)
    {
        var chosen = string.IsNullOrWhiteSpace(position)
            ? null
            : BulkBarPositions.Normalize(position) ?? throw ApiException.Validation(Messages.Error_BulkBar_UnknownPosition);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserBulkBars.FindAsync([user.Id], ct);
        if (chosen is null)
        {
            if (row is not null)
                db.UserBulkBars.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserBulkBarRow { OwnerId = user.Id, Position = chosen };
                db.UserBulkBars.Add(row);
            }

            row.Position = chosen;
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Describe(chosen);
    }

    private MyBulkBarDto Describe(string? chosen)
    {
        var fallback = BulkBarPositions.Effective(null, settings.GetText(InterfaceSettings.BulkBarPosition));
        return new MyBulkBarDto { Chosen = chosen, Default = fallback, Effective = BulkBarPositions.Effective(chosen, fallback) };
    }
}
