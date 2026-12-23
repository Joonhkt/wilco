using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>System rows of the settings table (state of a module, stored secret): reading the value, creating or replacing it.</summary>
internal static class AppSettingRows
{
    /// <summary>Raw value of a system row (null: absent).</summary>
    public static Task<string?> ValueAsync(this WilcoDbContext db, string key, CancellationToken ct) =>
        db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);

    /// <summary>Creates the row or replaces its value; the author is only written at creation.</summary>
    public static async Task UpsertAsync(this WilcoDbContext db, string key, string value, TimeProvider time, string createdBy, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null)
            db.AppSettings.Add(new SettingRow { Key = key, Value = value, UpdatedAt = time.GetUtcNow(), UpdatedBy = createdBy });
        else
            (row.Value, row.UpdatedAt) = (value, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}
