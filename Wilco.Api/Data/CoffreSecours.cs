using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>
///     Recovery code of the vault: an encrypted copy of the vault secrets and of the audit chain key, kept in the core database
///     (survives the loss of the connector volume), which only the code opens. The code is shown once, never stored or logged.
/// </summary>
public interface ICoffreSecours
{
    Task<CoffreSecoursEtatDto> EtatAsync(CancellationToken ct);

    /// <summary>New code (the old one no longer opens anything); the code is only returned by this call.</summary>
    Task<CoffreSecoursCreeDto> CreerAsync(AppUser user, CancellationToken ct);

    /// <summary>Puts back into the vault the secrets that are missing there and the audit chain key;
    /// wrong code counted, lockout after the configured number.</summary>
    Task<CoffreSecoursRestaureDto> RestaurerAsync(AppUser user, string code, CancellationToken ct);

    /// <summary>Copy taken again from the current secrets (vault present, data key in the vault); nothing without a created code.</summary>
    Task<bool> RafraichirAsync(CancellationToken ct);
}

/// <summary>Pure core: code (generation, shape), derivation and AES-GCM encryption.</summary>
internal static class CoffreSecoursCrypto
{
    /// <summary>Without 0, O, 1, I, L: can be copied by hand without confusion (31 characters, ~124 bits for 25).</summary>
    internal const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    internal const int Length = 25;
    internal const int Group = 5;
    internal const int Iterations = 600_000;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    internal static string Generate()
    {
        var chars = new char[Length];
        for (var i = 0; i < Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return string.Join('-', Enumerable.Range(0, Length / Group).Select(g => new string(chars, g * Group, Group)));
    }

    /// <summary>Typed code: uppercase, without spaces or dashes; null if it does not have the shape of a code.</summary>
    internal static string? Normalize(string? typed)
    {
        if (typed is null)
            return null;
        var clean = new string([.. typed.Where(c => !char.IsWhiteSpace(c) && c != '-').Select(char.ToUpperInvariant)]);
        return clean.Length == Length && clean.All(c => Alphabet.Contains(c, StringComparison.Ordinal)) ? clean : null;
    }

    internal static byte[] Derive(string normalized, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(normalized), salt, iterations, HashAlgorithmName.SHA256, 32);

    internal static byte[] Seal(byte[] key, byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    /// <summary>Null if the key is not the right one (tag rejected).</summary>
    internal static byte[]? Open(byte[] key, byte[] sealedBytes)
    {
        if (sealedBytes.Length < NonceSize + TagSize)
            return null;
        var plain = new byte[sealedBytes.Length - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(sealedBytes.AsSpan(0, NonceSize), sealedBytes.AsSpan(NonceSize + TagSize), sealedBytes.AsSpan(NonceSize, TagSize), plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    internal static string Fingerprint(byte[] bytes) => Convert.ToBase64String(SHA256.HashData(bytes));
}

/// <summary>Database row (<c>coffre_secours</c>, not exported): everything in it is encrypted, except the dates, the author and the attempt count.</summary>
internal sealed record CoffreSecoursLigne(
    string Salt,
    int Iterations,
    string WrappedKey,
    string KeyFingerprint,
    string Copy,
    string CopyFingerprint,
    int Secrets,
    DateTimeOffset CopiedAt,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    int Failures,
    DateTimeOffset? LockedUntil);

internal sealed class CoffreSecoursService(
    IDbContextFactory<WilcoDbContext> contexts,
    ICoffreSecrets coffre,
    CoffreTransfert transfert,
    AuditChainVault chaine,
    IEtatWilcoService etat,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<CoffreSecoursService> logger,
    IDatacenterRepository? datacenters = null,
    HealthAfterChange? health = null) : ICoffreSecours, IDisposable
{
    /// <summary>Only row of <c>coffre_secours</c> (not part of the configuration export: the copy belongs to this installation).</summary>
    internal const int RowId = 1;

    /// <summary>Data key in the vault: the copy is taken again without the code as long as the vault is there.</summary>
    internal static readonly CleSecret DataKey = CleSecret.DuCoeur("secours-cle");

    private readonly SemaphoreSlim _Gate = new(1, 1);

    public void Dispose() => _Gate.Dispose();

    public async Task<CoffreSecoursEtatDto> EtatAsync(CancellationToken ct) => State(await ReadAsync(ct));

    public async Task<CoffreSecoursCreeDto> CreerAsync(AppUser user, CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var code = CoffreSecoursCrypto.Generate();
            var salt = RandomNumberGenerator.GetBytes(16);
            var dataKey = RandomNumberGenerator.GetBytes(32);
            var wrapped = CoffreSecoursCrypto.Seal(CoffreSecoursCrypto.Derive(CoffreSecoursCrypto.Normalize(code)!, salt, CoffreSecoursCrypto.Iterations), dataKey);
            var (copy, fingerprint, count) = await SealCopyAsync(dataKey, ct);
            var now = time.GetUtcNow();
            var row = new CoffreSecoursLigne(Convert.ToBase64String(salt), CoffreSecoursCrypto.Iterations, Convert.ToBase64String(wrapped),
                CoffreSecoursCrypto.Fingerprint(dataKey), copy, fingerprint, count, now, now, user.Email, 0, null);
            // Key into the vault first, then the row: if the database refuses, the previous key comes back (otherwise the vault keeps a key that the
            // previous row does not know, and the copy is never refreshed again). The old code stays valid: its row has not moved.
            var previousKey = coffre.Lire(DataKey);
            coffre.Ecrire(DataKey, Convert.ToBase64String(dataKey));
            try
            {
                await WriteAsync(row, user.Email, ct);
            }
            catch
            {
                if (previousKey is { Length: > 0 })
                    coffre.Ecrire(DataKey, previousKey);
                else
                    coffre.Effacer(DataKey);
                throw;
            }

            await audit.LogAsync(user, AuditActions.VaultRescueCreate, AuditEntityTypes.Security, "coffre-secours", new AuditContext
            {
                EntityName = "Coffre", Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_Created), count)
            });
            // Health: "No vault rescue code" (block of the first datacenter) disappears when the check is run again, not at the next scheduled one.
            if (datacenters is not null)
                health?.Request(HealthResults.FirstId(await datacenters.GetAllAsync(ct)));
            return new CoffreSecoursCreeDto { Code = code, State = State(row) };
        }
        finally
        {
            _Gate.Release();
        }
    }

    public async Task<CoffreSecoursRestaureDto> RestaurerAsync(AppUser user, string code, CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var row = await ReadAsync(ct) ?? throw ApiException.InvalidState(Messages.Error_CoffreSecours_None);
            var now = time.GetUtcNow();
            if (row.LockedUntil is { } until && until > now)
                throw await RefuseAsync(user, "bloqué", ApiException.Locked(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Messages.Error_CoffreSecours_Locked, until.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture)), "coffre-secours"));
            var normalized = CoffreSecoursCrypto.Normalize(code) ?? throw ApiException.Validation(Messages.Error_CoffreSecours_Format);
            var kek = CoffreSecoursCrypto.Derive(normalized, Convert.FromBase64String(row.Salt), row.Iterations);
            if (CoffreSecoursCrypto.Open(kek, Convert.FromBase64String(row.WrappedKey)) is not { } dataKey)
                throw await WrongCodeAsync(user, row, now, ct);
            var plain = CoffreSecoursCrypto.Open(dataKey, Convert.FromBase64String(row.Copy))
                        ?? throw new InvalidOperationException("Copie de secours illisible avec la clé de données déballée.");
            var copied = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];

            var restored = 0;
            foreach (var cle in await transfert.ClesConnuesAsync(ct))
            {
                if (cle.Texte == AuditChainVault.CleDeLaChaine.Texte || !copied.TryGetValue(cle.Texte, out var value) || coffre.Lire(cle) is { Length: > 0 })
                    continue;
                coffre.Ecrire(cle, value);
                restored++;
            }

            var chainKeyRestored = false;
            if (copied.TryGetValue(AuditChainVault.CleDeLaChaine.Texte, out var chainKey) && Convert.FromBase64String(chainKey) is var key
                && (chaine.Key is not { } current || !current.AsSpan().SequenceEqual(key)))
            {
                chaine.RestaurerCle(key);
                chainKeyRestored = true;
                etat.RelireChaine();
            }

            coffre.Ecrire(DataKey, Convert.ToBase64String(dataKey));
            await WriteAsync(row with { Failures = 0, LockedUntil = null }, null, ct);
            await audit.LogAsync(user, AuditActions.VaultRescueRestore, AuditEntityTypes.Security, "coffre-secours", new AuditContext
            {
                EntityName = "Coffre", Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_Restored), restored, chainKeyRestored ? 1 : 0)
            });
            logger.LogWarning("Coffre : restauré par le code de secours, {Count} secret(s) remis, clé de la chaîne remise : {Chain}", restored, chainKeyRestored);
            return new CoffreSecoursRestaureDto { Restored = restored, ChainKeyRestored = chainKeyRestored };
        }
        finally
        {
            _Gate.Release();
        }
    }

    public async Task<bool> RafraichirAsync(CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            if (await ReadAsync(ct) is not { } row || coffre.Lire(DataKey) is not { Length: > 0 } stored)
                return false;
            var dataKey = Convert.FromBase64String(stored);
            // Vault rebuilt without this key (loss): the previous copy is kept as is, only the code reopens it.
            if (CoffreSecoursCrypto.Fingerprint(dataKey) != row.KeyFingerprint)
                return false;
            var (copy, fingerprint, count) = await SealCopyAsync(dataKey, ct);
            if (fingerprint == row.CopyFingerprint)
                return false;
            await WriteAsync(row with { Copy = copy, CopyFingerprint = fingerprint, Secrets = count, CopiedAt = time.GetUtcNow() }, null, ct);
            return true;
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task<(string Copy, string Fingerprint, int Count)> SealCopyAsync(byte[] dataKey, CancellationToken ct)
    {
        var secrets = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var cle in await transfert.ClesConnuesAsync(ct))
            if (coffre.Lire(cle) is { Length: > 0 } value)
                secrets[cle.Texte] = value;
        var plain = JsonSerializer.SerializeToUtf8Bytes(secrets);
        return (Convert.ToBase64String(CoffreSecoursCrypto.Seal(dataKey, plain)), CoffreSecoursCrypto.Fingerprint([.. dataKey, .. plain]), secrets.Count);
    }

    private async Task<ApiException> WrongCodeAsync(AppUser user, CoffreSecoursLigne row, DateTimeOffset now, CancellationToken ct)
    {
        var max = (int)settings.GetInteger(CoffreSecoursSettings.Attempts);
        var failures = row.Failures + 1;
        if (failures >= max)
        {
            var until = now.AddMinutes(settings.GetInteger(CoffreSecoursSettings.LockMinutes));
            await WriteAsync(row with { Failures = 0, LockedUntil = until }, null, ct);
            return await RefuseAsync(user, "code faux, bloqué", ApiException.Locked(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Messages.Error_CoffreSecours_Locked, until.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture)), "coffre-secours"));
        }

        await WriteAsync(row with { Failures = failures }, null, ct);
        return await RefuseAsync(user, "code faux", ApiException.Validation(string.Format(System.Globalization.CultureInfo.CurrentCulture,
            Messages.Error_CoffreSecours_Wrong, max - failures)));
    }

    private async Task<ApiException> RefuseAsync(AppUser user, string reason, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.VaultRescueRestore, AuditEntityTypes.Security, "coffre-secours", new AuditContext
        {
            EntityName = "Coffre", Success = false, Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_Refused), reason)
        });
        return refusal;
    }

    private async Task<CoffreSecoursLigne?> ReadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var json = await db.CoffreSecours.AsNoTracking().Where(s => s.Id == RowId).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<CoffreSecoursLigne>(json);
    }

    private async Task WriteAsync(CoffreSecoursLigne row, string? author, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var json = JsonSerializer.Serialize(row);
        var existing = await db.CoffreSecours.FirstOrDefaultAsync(s => s.Id == RowId, ct);
        if (existing is null)
        {
            db.CoffreSecours.Add(new CoffreSecoursRow { Id = RowId, Value = json, UpdatedAt = time.GetUtcNow(), UpdatedBy = author ?? "" });
        }
        else
        {
            existing.Value = json;
            existing.UpdatedAt = time.GetUtcNow();
            if (author is not null)
                existing.UpdatedBy = author;
        }

        await db.SaveChangesAsync(ct);
    }

    private static CoffreSecoursEtatDto State(CoffreSecoursLigne? row) => row is null
        ? new CoffreSecoursEtatDto()
        : new CoffreSecoursEtatDto
        {
            Exists = true, CreatedAt = row.CreatedAt, CreatedBy = row.CreatedBy, CopiedAt = row.CopiedAt, Secrets = row.Secrets, LockedUntil = row.LockedUntil
        };
}

/// <summary>Takes the backup copy again at the configured interval (nothing without a code, nothing if the vault has lost its data key).</summary>
internal sealed class CoffreSecoursGardien(ICoffreSecours secours, ISettingsService settings, ILogger<CoffreSecoursGardien> logger)
    : Microsoft.Extensions.Hosting.BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(settings.GetInteger(CoffreSecoursSettings.RefreshMinutes)), stoppingToken);
                await secours.RafraichirAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Coffre : copie de secours non reprise ({Message})", ex.Message);
            }
        }
    }
}
