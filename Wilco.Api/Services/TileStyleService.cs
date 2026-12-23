using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Style of the CPU and RAM tiles of the VM page for each person: their choice in My account (1 to 4) and the details under the
///     circle. Stored like the display size: one row per person, removed when it goes back to style 1 without details.
/// </summary>
public interface ITileStyleService
{
    /// <summary>The person's style: their choice, otherwise style 1 without details.</summary>
    Task<MyTileStyleDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the choice; a null field stays as is; a style outside 1 to 4 is refused.</summary>
    Task<MyTileStyleDto> SetAsync(AppUser user, int? style, bool? showDetails, CancellationToken ct);
}

internal sealed class TileStyleService(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : ITileStyleService
{
    /// <summary>One save at a time per person (read then written): two tabs at the same time do not fail.</summary>
    private readonly KeyedLocks _Locks = new();

    public async Task<MyTileStyleDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserTileStyles.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == user.Id, ct);
        return Describe(row?.Style, row?.ShowDetails ?? false);
    }

    public async Task<MyTileStyleDto> SetAsync(AppUser user, int? style, bool? showDetails, CancellationToken ct)
    {
        if (style is not null && UsageTileStyles.Normalize(style) is null)
            throw ApiException.Validation(Messages.Error_TileStyle_Unknown);
        using var held = await _Locks.EnterAsync(user.Id, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserTileStyles.FindAsync([user.Id], ct);
        var newStyle = (int)UsageTileStyles.Effective(style ?? row?.Style);
        var newDetails = showDetails ?? row?.ShowDetails ?? false;
        if (newStyle == (int)UsageTileStyles.Default && !newDetails)
        {
            if (row is not null)
                db.UserTileStyles.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserTileStyleRow { OwnerId = user.Id };
                db.UserTileStyles.Add(row);
            }

            row.Style = newStyle;
            row.ShowDetails = newDetails;
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Describe(newStyle, newDetails);
    }

    private static MyTileStyleDto Describe(int? style, bool showDetails) =>
        new() { Style = (int)UsageTileStyles.Effective(style), ShowDetails = showDetails, Default = (int)UsageTileStyles.Default };
}
