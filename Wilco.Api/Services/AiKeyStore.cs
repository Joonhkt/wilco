using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Claude API key entered in Settings: encrypted (AES-256-GCM, master key) in a reserved row of the settings
///     ("systeme.ia.cle", outside the catalogue, ignored by <see cref="SettingsService" />), never returned or logged. Kept in memory after
///     the first read.
/// </summary>
public interface IAiKeyStore
{
    /// <summary>Key in clear, or null if none is entered (or if it is unreadable: master key changed).</summary>
    Task<string?> GetAsync(CancellationToken ct);

    Task SetAsync(string key, AppUser user, CancellationToken ct);

    Task DeleteAsync(AppUser user, CancellationToken ct);

    /// <summary>Key read again from the database at the next read (database replaced by an import).</summary>
    void Forget();
}

internal sealed class AiKeyStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time, ILogger<AiKeyStore> logger)
    : IAiKeyStore, IDisposable
{
    /// <summary>Settings row that keeps the key ("systeme." prefix: never read as a catalogue setting).</summary>
    internal const string RowKey = "systeme.ia.cle";

    private readonly SemaphoreSlim _Lock = new(1, 1);

    // Key read (null: not yet read or forgotten): a single object replaced at once, never a key and a flag read at different times.
    private sealed record Loaded(string? Key);

    private volatile Loaded? _State;

    // Goes up at each forget: a database read started before a forget does not replace the state with a key that has become outdated.
    private int _Generation;

    public async Task<string?> GetAsync(CancellationToken ct)
    {
        if (_State is { } known)
            return known.Key;
        await _Lock.WaitAsync(ct);
        try
        {
            if (_State is { } again)
                return again.Key;
            var generation = Volatile.Read(ref _Generation);
            await using var db = await contexts.CreateDbContextAsync(ct);
            var stored = await db.AppSettings.AsNoTracking().Where(s => s.Key == RowKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
            var read = new Loaded(Decrypt(stored));
            if (Volatile.Read(ref _Generation) == generation)
                _State = read;
            return read.Key;
        }
        finally
        {
            _Lock.Release();
        }
    }

    public void Forget()
    {
        Interlocked.Increment(ref _Generation);
        _State = null;
    }

    public async Task SetAsync(string key, AppUser user, CancellationToken ct)
    {
        await _Lock.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == RowKey, ct);
            // Key in the connector's vault: empty value in the database, except in case of a rollback to a version without a vault.
            var value = secrets.Colonne(key);
            if (row is null)
                db.AppSettings.Add(new SettingRow { Key = RowKey, Value = value, UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email });
            else
            {
                row.Value = value;
                row.UpdatedAt = time.GetUtcNow();
                row.UpdatedBy = user.Email;
            }

            await db.SaveWithVaultAsync(() => secrets.Ecrire(SecretsIntegrations.Ia, RowKey, key), ct);
            _State = new Loaded(key);
        }
        finally
        {
            _Lock.Release();
        }
    }

    public async Task DeleteAsync(AppUser user, CancellationToken ct)
    {
        await _Lock.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.AppSettings.Where(s => s.Key == RowKey).ExecuteDeleteAsync(ct);
            secrets.Effacer(SecretsIntegrations.Ia, RowKey);
            _State = new Loaded(null);
        }
        finally
        {
            _Lock.Release();
        }
    }

    public void Dispose() => _Lock.Dispose();

    private string? Decrypt(string? stored)
    {
        try
        {
            return secrets.Lire(SecretsIntegrations.Ia, RowKey, stored) is { Length: > 0 } key ? key : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            logger.LogWarning("Clé d'API Claude illisible (clé maître changée ?) : ignorée");
            return null;
        }
    }
}
