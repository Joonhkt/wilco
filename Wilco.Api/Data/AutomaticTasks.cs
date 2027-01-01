using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>
///     "Allow the automatic tasks", once for each access point: a point just added gets a row, and what wilco does by itself leaves it alone until a
///     person takes the row away. No row: the tasks run, as on every point that was there before this rule. Same rows as in the other core, which
///     shares the database. What a person plans or asks for on a point that waits goes on.
/// </summary>
internal static class AutomaticTasks
{
    private const string Rows = "systeme.auto.attente.";

    /// <summary>Nothing is done there.</summary>
    private const string Waits = "attente";

    /// <summary>A person asked for the accounts there: wilco keeps them up to date, the rest waits.</summary>
    private const string Accounts = "comptes";

    private static string Key(string endpointId) => Rows + endpointId;

    /// <summary>To save with the point that is added.</summary>
    public static void AddAutomaticWait(this WilcoDbContext db, string endpointId, DateTimeOffset now) =>
        db.AppSettings.Add(new SettingRow { Key = Key(endpointId), Value = Waits, UpdatedAt = now.ToUniversalTime(), UpdatedBy = "systeme" });

    /// <summary>Points that wait → true: a person has asked for the accounts there.</summary>
    public static async Task<IReadOnlyDictionary<string, bool>> AutomaticWaitsAsync(this WilcoDbContext db, CancellationToken ct) =>
        await db.AppSettings.AsNoTracking().Where(s => s.Key.StartsWith(Rows))
            .ToDictionaryAsync(s => s.Key[Rows.Length..], s => s.Value == Accounts, StringComparer.Ordinal, ct);

    /// <summary>A person asks for the accounts of a point that waits. No wait: nothing changes.</summary>
    public static Task KeepAccountsAsync(this WilcoDbContext db, string endpointId, CancellationToken ct) =>
        db.AppSettings.Where(s => s.Key == Key(endpointId)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Value, Accounts), ct);

    /// <summary>Allowed, or the point is deleted.</summary>
    public static Task EndAutomaticWaitAsync(this WilcoDbContext db, string endpointId, CancellationToken ct) =>
        db.AppSettings.Where(s => s.Key == Key(endpointId)).ExecuteDeleteAsync(ct);

    /// <summary>Where wilco may act by itself. The waits are read after the points: one added in between is seen.</summary>
    public static async Task<IReadOnlyList<DatacenterRecord>> GetAutomaticAsync(this IEndpointRepository points, CancellationToken ct)
    {
        var all = await points.GetAllAsync(ct);
        var waits = await points.GetAutomaticWaitsAsync(ct);
        return [.. all.Where(p => !waits.ContainsKey(p.Id))];
    }

    /// <summary>Where a general pass looks after the accounts: also on a point that waits, once a person has asked for them there.</summary>
    public static async Task<IReadOnlyList<DatacenterRecord>> GetWithAccountsAsync(this IEndpointRepository points, CancellationToken ct)
    {
        var all = await points.GetAllAsync(ct);
        var waits = await points.GetAutomaticWaitsAsync(ct);
        return [.. all.Where(p => !waits.TryGetValue(p.Id, out var asked) || asked)];
    }
}
