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
///     Window of each person's live charts: the last chosen (5, 15 or 60 min), otherwise that of Settings ›
///     Interface › Live. One row per person, removed when they go back to the default.
/// </summary>
public interface ILiveWindowService
{
    Task<MyLiveWindowDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Saves the person's choice; null: back to the window of the Settings.</summary>
    Task<MyLiveWindowDto> SetAsync(AppUser user, int? minutes, CancellationToken ct);
}

internal sealed class LiveWindowService(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, TimeProvider time) : ILiveWindowService
{
    public async Task<MyLiveWindowDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserLiveWindows.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == user.Id, ct);
        return Describe(LiveWindows.Normalize(row?.Minutes));
    }

    public async Task<MyLiveWindowDto> SetAsync(AppUser user, int? minutes, CancellationToken ct)
    {
        int? chosen = minutes is null ? null : LiveWindows.Normalize(minutes) ?? throw ApiException.Validation(Messages.Error_LiveWindow_Unknown);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserLiveWindows.FindAsync([user.Id], ct);
        if (chosen is null)
        {
            if (row is not null)
                db.UserLiveWindows.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserLiveWindowRow { OwnerId = user.Id };
                db.UserLiveWindows.Add(row);
            }

            row.Minutes = chosen.Value;
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Describe(chosen);
    }

    private MyLiveWindowDto Describe(int? chosen)
    {
        var fallback = LiveWindows.Effective(null, LiveWindows.Parse(settings.GetText(DirectSettings.DefaultWindow)));
        return new MyLiveWindowDto { Chosen = chosen, Default = fallback, Effective = LiveWindows.Effective(chosen, fallback) };
    }
}
