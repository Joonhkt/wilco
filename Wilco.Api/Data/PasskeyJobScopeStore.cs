using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Data;

/// <summary>Persisted passkey scopes of the scheduled jobs, recurrences and API tokens (one per reference).</summary>
public interface IPasskeyJobScopeStore
{
    /// <summary>
    ///     Keeps the proof with its <paramref name="owner" /> job ("plan:12"); an older proof of this job is replaced. The
    ///     signed reference (<see cref="PorteePasskey.Job" />) stays in the proof: the connector counts its executions by it.
    /// </summary>
    Task SaveAsync(string owner, PreuvePortee preuve, CancellationToken ct);

    /// <summary>Proof and executions done of a reference, null if none or revoked.</summary>
    Task<(PreuvePortee Preuve, int Runs)?> GetAsync(string reference, CancellationToken ct);

    /// <summary>
    ///     One more execution (start accepted by the connector; for display, the connector keeps its own count); false if the scope is no longer
    ///     there or was revoked.
    /// </summary>
    Task<bool> CountRunAsync(string reference, CancellationToken ct);

    /// <summary>Removes the scope of a reference (schedule deleted, token revoked) or of a whole person (departure, passkey removed).</summary>
    Task DeleteAsync(string? reference, string? userId, CancellationToken ct);

    /// <summary>Removes the scopes whose reference starts with <paramref name="prefix" /> (token revoked: one proof per datacenter).</summary>
    Task DeletePrefixAsync(string prefix, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    ///     Revokes the kept scopes of <paramref name="userId" />: on one datacenter and only its schedules
    ///     (<paramref name="datacenterId" />, disarming), or all of them (null: passkey removed, person gone, right removed); returns their
    ///     proofs, to revoke them on the remote connector too. An already revoked scope is not returned.
    /// </summary>
    Task<IReadOnlyList<PreuvePortee>> RevokeAsync(string userId, string? datacenterId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PreuvePortee>>([]);

    /// <summary>True if the scope of this reference was revoked (run refused, clear reason).</summary>
    Task<bool> RevokedAsync(string reference, CancellationToken ct) => Task.FromResult(false);

    /// <summary>True if <paramref name="userId" /> is a disabled or deleted database account; an Entra person is not seen there.</summary>
    Task<bool> PersonGoneAsync(string userId, CancellationToken ct) => Task.FromResult(false);
}

internal sealed class PasskeyJobScopeStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<PasskeyJobScopeStore>? logger = null)
    : IPasskeyJobScopeStore
{
    public async Task SaveAsync(string owner, PreuvePortee preuve, CancellationToken ct)
    {
        _ = preuve.Portee.Job ?? throw new ArgumentException("Portée sans référence de job", nameof(preuve));
        var reference = owner;
        var json = JsonSerializer.Serialize(preuve);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Same signature sent again after its revocation: it would be back in force, its count at zero.
        if (await db.PasskeyJobScopes.AnyAsync(r => r.ProofJson == json && r.RevokedAt != null, ct))
            throw Exceptions.ApiException.Validation(Entities.Resources.Messages.Error_Passkey_Scope);
        await db.PasskeyJobScopes.Where(r => r.Reference == reference).ExecuteDeleteAsync(ct);
        db.PasskeyJobScopes.Add(new PasskeyJobScopeRow
        {
            Reference = reference, UserId = preuve.Portee.Oid, DatacenterId = preuve.Portee.Datacenter, ProofJson = json,
            CreatedAt = time.GetUtcNow(), ExpiresAt = preuve.Portee.Fin
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<(PreuvePortee Preuve, int Runs)?> GetAsync(string reference, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.PasskeyJobScopes.AsNoTracking().FirstOrDefaultAsync(r => r.Reference == reference && r.RevokedAt == null, ct);
        return row is null || JsonSerializer.Deserialize<PreuvePortee>(row.ProofJson) is not { } preuve ? null : (preuve, row.Runs);
    }

    public async Task<bool> CountRunAsync(string reference, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.PasskeyJobScopes.Where(r => r.Reference == reference && r.RevokedAt == null).ExecuteUpdateAsync(u => u.SetProperty(r => r.Runs, r => r.Runs + 1), ct) > 0;
    }

    public async Task DeleteAsync(string? reference, string? userId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.PasskeyJobScopes.Where(r => (reference != null && r.Reference == reference) || (userId != null && r.UserId == userId)).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<PreuvePortee>> RevokeAsync(string userId, string? datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.PasskeyJobScopes.Where(r => r.UserId == userId && r.RevokedAt == null
            && (datacenterId == null || (r.DatacenterId == datacenterId && !r.Reference.StartsWith(PasskeyTokenPrefix)))).ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var row in rows)
            row.RevokedAt = now;
        await db.SaveChangesAsync(ct);
        return [.. rows.Select(Read).OfType<PreuvePortee>()];
    }

    /// <summary>Proof of a revoked row; null (and logged) if it cannot be read: the others still have to be revoked on the remote connector.</summary>
    private PreuvePortee? Read(PasskeyJobScopeRow row)
    {
        try
        {
            return JsonSerializer.Deserialize<PreuvePortee>(row.ProofJson);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            logger?.LogError(ex, "Portée passkey {Reference} révoquée ici, mais illisible : non révoquée au connecteur distant", row.Reference);
            return null;
        }
    }

    public async Task<bool> RevokedAsync(string reference, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.PasskeyJobScopes.AnyAsync(r => r.Reference == reference && r.RevokedAt != null, ct);
    }

    public async Task<bool> PersonGoneAsync(string userId, CancellationToken ct)
    {
        if (!userId.StartsWith(Entities.Services.AccountRules.LocalPrefix, StringComparison.Ordinal))
            return false;
        var id = userId[Entities.Services.AccountRules.LocalPrefix.Length..];
        await using var db = await contexts.CreateDbContextAsync(ct);
        return !await db.Users.AnyAsync(u => u.Id == id && u.Enabled, ct);
    }

    /// <summary>Reference of an API token scope ("jeton:…"): not a schedule, a disarming does not touch it.</summary>
    private const string PasskeyTokenPrefix = "jeton:";

    public async Task DeletePrefixAsync(string prefix, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.PasskeyJobScopes.Where(r => r.Reference.StartsWith(prefix)).ExecuteDeleteAsync(ct);
    }
}
