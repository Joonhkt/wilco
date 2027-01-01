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

    /// <summary>
    ///     New code (the old one no longer opens anything); the code is only returned by this call. What the vault has lost stays in the copy. A copy
    ///     that the vault can no longer open is refused (<see cref="ApiErrorCodes.RescueCopyWouldBeLost" />), unless <paramref name="giveUp" /> is the
    ///     context of that very refusal.
    /// </summary>
    Task<CoffreSecoursCreeDto> CreerAsync(AppUser user, CancellationToken ct, string? giveUp = null);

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

    /// <summary>Entry of the copy beside a secret: where it was given for (<see cref="SecretDestination.ToText" />); absent from older copies.</summary>
    private const string DestinationPrefix = "Destination:";

    private readonly SemaphoreSlim _Gate = new(1, 1);

    public void Dispose() => _Gate.Dispose();

    public async Task<CoffreSecoursEtatDto> EtatAsync(CancellationToken ct) => State(await ReadAsync(ct));

    public async Task<CoffreSecoursCreeDto> CreerAsync(AppUser user, CancellationToken ct, string? giveUp = null)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var old = await ReadAsync(ct);
            var previous = old is null ? null : OpenCopy(old);
            var givenUp = old is not null && previous is null ? await GiveUpAsync(user, old, giveUp, ct) : null;
            var code = CoffreSecoursCrypto.Generate();
            var salt = RandomNumberGenerator.GetBytes(16);
            var dataKey = RandomNumberGenerator.GetBytes(32);
            var wrapped = CoffreSecoursCrypto.Seal(CoffreSecoursCrypto.Derive(CoffreSecoursCrypto.Normalize(code)!, salt, CoffreSecoursCrypto.Iterations), dataKey);
            var (copy, fingerprint, count) = await SealCopyAsync(dataKey, previous, ct);
            var now = time.GetUtcNow();
            var row = new CoffreSecoursLigne(Convert.ToBase64String(salt), CoffreSecoursCrypto.Iterations, Convert.ToBase64String(wrapped),
                CoffreSecoursCrypto.Fingerprint(dataKey), copy, fingerprint, count, now, now, user.Email, 0, null);
            // The row, then the key into the vault, then the commit: whatever stops in between, the vault keeps the key of the row in place (otherwise the
            // copy is never refreshed again) and the old code stays valid. Commit refused: the previous key comes back.
            var previousKey = coffre.Lire(DataKey);
            try
            {
                await WriteAsync(row, user.Email, ct, () => coffre.Ecrire(DataKey, Convert.ToBase64String(dataKey)));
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
                         + (givenUp is null ? null : Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_GivenUp), givenUp))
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

            var (restored, setAside) = (0, 0);
            var destinations = await DestinationsAsync(ct);
            foreach (var cle in await transfert.ClesConnuesAsync(ct))
            {
                if (cle.Texte == AuditChainVault.CleDeLaChaine.Texte || !copied.TryGetValue(cle.Texte, out var value) || coffre.Lire(cle) is { Length: > 0 })
                    continue;
                if (!StillGoesThere(copied, cle, destinations))
                {
                    logger.LogWarning("Coffre : secret {Cle} de la copie laissé de côté, sa destination a changé depuis (à ressaisir)", cle);
                    setAside++;
                    continue;
                }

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
                         + (setAside == 0 ? null : Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_SetAside), setAside))
            });
            logger.LogWarning("Coffre : restauré par le code de secours, {Count} secret(s) remis, clé de la chaîne remise : {Chain}", restored, chainKeyRestored);
            return new CoffreSecoursRestaureDto { Restored = restored, ChainKeyRestored = chainKeyRestored, SetAside = setAside };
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
            // Vault rebuilt without the key of the copy (loss): the previous copy is kept as is, only the code reopens it.
            if (await ReadAsync(ct) is not { } row || KeyOf(row) is not { } dataKey)
                return false;
            var (copy, fingerprint, count) = await SealCopyAsync(dataKey, OpenCopy(row), ct);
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

    /// <summary>Key of the copy, null when the vault has lost it or holds another one.</summary>
    private byte[]? KeyOf(CoffreSecoursLigne row) =>
        coffre.Lire(DataKey) is { Length: > 0 } stored && Convert.FromBase64String(stored) is var key && CoffreSecoursCrypto.Fingerprint(key) == row.KeyFingerprint
            ? key
            : null;

    /// <summary>What the copy holds, null when the vault cannot open it.</summary>
    private Dictionary<string, string>? OpenCopy(CoffreSecoursLigne row) =>
        KeyOf(row) is { } key && CoffreSecoursCrypto.Open(key, Convert.FromBase64String(row.Copy)) is { } plain
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(plain)
            : null;

    /// <summary>
    ///     The vault cannot open the copy in place, so a new code would erase it with what it alone holds: refused, audited, with the names of the secrets
    ///     absent from the vault. Returns those names when <paramref name="giveUp" /> accepts this very loss.
    /// </summary>
    private async Task<string> GiveUpAsync(AppUser user, CoffreSecoursLigne old, string? giveUp, CancellationToken ct)
    {
        var absent = (await transfert.ClesConnuesAsync(ct)).Where(cle => coffre.Lire(cle) is not { Length: > 0 }).Select(cle => cle.Texte)
            .Order(StringComparer.Ordinal).ToList();
        var names = absent.Count == 0 ? "-" : string.Join(", ", absent);
        var word = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{old.CreatedAt.UtcTicks}\n{old.CopiedAt.UtcTicks}\n{names}")));
        if (giveUp == word)
        {
            logger.LogWarning("Coffre : ancienne copie de secours abandonnée, secrets absents du coffre : {Names}", names);
            return names;
        }

        await audit.LogAsync(user, AuditActions.VaultRescueCreate, AuditEntityTypes.Security, "coffre-secours", new AuditContext
        {
            EntityName = "Coffre", Success = false, Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.AuditText_CoffreSecours_CreateRefused), names)
        });
        throw new ApiException(ApiErrorCodes.RescueCopyWouldBeLost, string.Format(System.Globalization.CultureInfo.CurrentCulture,
            Messages.Error_CoffreSecours_ForeignCopy, names), StatusCodes.Status409Conflict, context: word);
    }

    /// <summary>
    ///     Copy of the secrets of the vault, each with its destination. A secret of the <paramref name="previous" /> copy that the vault has lost since, and
    ///     that its row still expects at the same destination, stays in the copy: a poorer vault never empties it.
    /// </summary>
    private async Task<(string Copy, string Fingerprint, int Count)> SealCopyAsync(byte[] dataKey, Dictionary<string, string>? previous, CancellationToken ct)
    {
        var secrets = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var destinations = await DestinationsAsync(ct);
        var (count, lost) = (0, 0);
        foreach (var cle in await transfert.ClesConnuesAsync(ct))
        {
            var value = coffre.Lire(cle);
            if (value is not { Length: > 0 } && previous is not null && previous.TryGetValue(cle.Texte, out value) && StillGoesThere(previous, cle, destinations))
                lost++;
            else if (coffre.Lire(cle) is not { Length: > 0 })
                continue;
            secrets[cle.Texte] = value!;
            if (destinations.TryGetValue(cle, out var destination))
                secrets[DestinationPrefix + cle.Texte] = destination.ToText();
            count++;
        }

        if (lost > 0)
            logger.LogWarning("Coffre : {Count} secret(s) absent(s) du coffre gardé(s) dans la copie de secours (coffre perdu ? à restaurer avec le code)", lost);
        var plain = JsonSerializer.SerializeToUtf8Bytes(secrets);
        return (Convert.ToBase64String(CoffreSecoursCrypto.Seal(dataKey, plain)), CoffreSecoursCrypto.Fingerprint([.. dataKey, .. plain]), count);
    }

    /// <summary>Where each secret of the vault goes today, according to the database.</summary>
    private async Task<Dictionary<CleSecret, SecretDestination>> DestinationsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await SecretDestinations.ReadAsync(db, ct);
    }

    /// <summary>The secret of a copy may still go where its row sends it today; a copy from before the destinations says nothing: accepted as before.</summary>
    private static bool StillGoesThere(Dictionary<string, string> copy, CleSecret cle, Dictionary<CleSecret, SecretDestination> today) =>
        !today.TryGetValue(cle, out var now) || !copy.TryGetValue(DestinationPrefix + cle.Texte, out var text) || SecretDestination.Parse(text)?.Covers(now) == true;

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

    private async Task WriteAsync(CoffreSecoursLigne row, string? author, CancellationToken ct, Action? vault = null)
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

        await db.SaveWithVaultAsync(vault, ct);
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
