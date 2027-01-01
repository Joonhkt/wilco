using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Last sign-out of each person, kept in the database: a restart of the interface no longer forgets it.</summary>
public interface ISignOutStore
{
    /// <summary>Sign-out at this instant (Unix milliseconds); an older one than the one already noted changes nothing.</summary>
    Task RecordAsync(string principalId, long atMilliseconds, CancellationToken ct);

    /// <summary>Last sign-out (Unix milliseconds), or null: never signed out.</summary>
    Task<long?> LastAsync(string principalId, CancellationToken ct);
}

internal sealed class SignOutStore(IDbContextFactory<WilcoDbContext> contexts) : ISignOutStore
{
    /// <summary>Row that counts for everybody: the database was replaced, the sessions opened on the previous one close.</summary>
    internal const string Everyone = "*";

    public async Task RecordAsync(string principalId, long atMilliseconds, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // A single statement: two tabs signing out at the same time do not collide.
        await WriteAsync(db, principalId, atMilliseconds, ct);
    }

    internal static Task WriteAsync(WilcoDbContext db, string principalId, long atMilliseconds, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO sign_outs (principal_id, at_milliseconds) VALUES ({principalId}, {atMilliseconds})
            ON CONFLICT (principal_id) DO UPDATE SET at_milliseconds = GREATEST(sign_outs.at_milliseconds, EXCLUDED.at_milliseconds)
            """, ct);

    public async Task<long?> LastAsync(string principalId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.SignOuts.AsNoTracking().Where(s => s.PrincipalId == principalId || s.PrincipalId == Everyone).MaxAsync(s => (long?)s.AtMilliseconds, ct);
    }
}
