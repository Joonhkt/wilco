using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     "Snapshot before a package update" of each person: "Yes" by default; their choice in My account, also retained
///     when they change the box of the dialog at launch. Stored like the display size: one row per person, removed
///     when it goes back to "Yes".
/// </summary>
public interface ISnapshotBeforeUpdateService
{
    /// <summary>The person's choice ("Yes" without a row).</summary>
    Task<MySnapshotBeforeUpdateDto> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Retains "Yes" or "No".</summary>
    Task<MySnapshotBeforeUpdateDto> SetAsync(AppUser user, bool enabled, CancellationToken ct);
}

internal sealed class SnapshotBeforeUpdateService(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : ISnapshotBeforeUpdateService
{
    /// <summary>One save at a time per person (read then written): two tabs at the same time do not fail.</summary>
    private readonly KeyedLocks _Locks = new();

    public async Task<MySnapshotBeforeUpdateDto> GetAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserSnapshotBeforeUpdates.AsNoTracking().FirstOrDefaultAsync(x => x.OwnerId == user.Id, ct);
        return Describe(row?.Enabled);
    }

    public async Task<MySnapshotBeforeUpdateDto> SetAsync(AppUser user, bool enabled, CancellationToken ct)
    {
        using var held = await _Locks.EnterAsync(user.Id, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.UserSnapshotBeforeUpdates.FindAsync([user.Id], ct);
        if (enabled == SnapshotBeforeUpdatePreference.Default)
        {
            if (row is not null)
                db.UserSnapshotBeforeUpdates.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserSnapshotBeforeUpdateRow { OwnerId = user.Id };
                db.UserSnapshotBeforeUpdates.Add(row);
            }

            row.Enabled = enabled;
            row.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return Describe(enabled);
    }

    private static MySnapshotBeforeUpdateDto Describe(bool? chosen) =>
        new() { Enabled = SnapshotBeforeUpdatePreference.Effective(chosen), Default = SnapshotBeforeUpdatePreference.Default };
}
