using System.Diagnostics.CodeAnalysis;
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Entities.Services;

/// <summary>The parts of a configuration export (Administration › Export / Import), in the order of the dialog.</summary>
public static class ConfigurationParts
{
    public const string Settings = "reglages";
    public const string Datacenters = "datacenters";
    public const string Rights = "droits";
    public const string Themes = "themes";
    public const string Schedules = "programmations";

    /// <summary>Integrations (mail, Teams, Odoo, connectors), reverse proxy and SSH keys of {app}; the keys only encrypted.</summary>
    public const string Integrations = "integrations";

    /// <summary>Firewall profiles (Tools › Firewall profiles): merged by key, without secrets; not in "Themes and brand".</summary>
    public const string FirewallProfiles = "profils-pare-feu";

    /// <summary>All the parts, in the order of the dialog.</summary>
    public static IReadOnlyList<string> All { get; } = [Settings, Datacenters, Rights, Themes, Schedules, FirewallProfiles, Integrations];

    /// <summary>File name of a part in the package.</summary>
    public static string FileOf(string part) => part + ".json";
}

/// <summary>The demo package, shipped only in the demo image (<c>/app/demo/wilco-demo.zip</c>).</summary>
public static class ConfigurationDemo
{
    public const string FileName = "wilco-demo.zip";

    /// <summary>Export password of the demo package: its only secrets are the tokens of the fake Proxmox.</summary>
    public const string Password = "wilco-demo-faux-proxmox";
}

/// <summary>Tokens, passwords and keys: left out of the file, or encrypted with the export password; never in clear text.</summary>
public enum ConfigurationSecrets
{
    Excluded,
    Encrypted
}

/// <summary>Merge adds and updates; Replace also removes what is not in the file.</summary>
public enum ConfigurationImportMode
{
    Merge,
    Replace
}

/// <summary>File version compared with the application version: newer or unreadable, it is refused.</summary>
public enum ConfigurationVersionStatus
{
    Same,
    Older,
    Newer,
    Invalid
}

/// <summary>A part of the package: its key, its file and its number of rows.</summary>
public sealed record ConfigurationPartInfo(string Key, string File, int Count);

/// <summary>The manifest (<c>manifeste.json</c>): application version, date, author, parts and encryption of the secrets.</summary>
public sealed record ConfigurationManifest
{
    /// <summary>Package format: an unknown format is refused.</summary>
    public int Format { get; init; } = ConfigurationPackage.CurrentFormat;

    public required string AppVersion { get; init; }
    public DateTimeOffset ExportedAt { get; init; }
    public string ExportedBy { get; init; } = "";
    public ConfigurationSecrets Secrets { get; init; }

    /// <summary>Salt of the PBKDF2 derivation (base 64), with encrypted secrets.</summary>
    public string? Salt { get; init; }

    /// <summary>PBKDF2 iterations, with encrypted secrets.</summary>
    public int Iterations { get; init; }

    /// <summary>Encrypted witness: at import, it tells whether the password is the right one, before any write.</summary>
    public string? Check { get; init; }

    public IReadOnlyList<ConfigurationPartInfo> Parts { get; init; } = [];

    /// <summary>Size of the full database (<c>pg_dump</c> dump before encryption); 0: no database in the package.</summary>
    public long DatabaseBytes { get; init; }
}

/// <summary>A package that was read: its manifest and the content of each part (table → rows).</summary>
/// <remarks><paramref name="Database" />: the full database, still encrypted with the export password (null: no database).</remarks>
public sealed record ConfigurationPackageContent(ConfigurationManifest Manifest, IReadOnlyDictionary<string, JsonObject> Parts, byte[]? Database = null);

/// <summary>Package refused when read (not an export of the application, missing part, too large).</summary>
public sealed class ConfigurationPackageException(string reason) : Exception(reason);

/// <summary>
///     Reading and writing the <c>.zip</c> package of an export: <c>manifeste.json</c> then one JSON per part (<c>{ "table": [rows] }</c>).
///     Pure core: no database, no secret in clear text (the API layer encrypts or removes the secrets before writing).
/// </summary>
public static class ConfigurationPackage
{
    public const int CurrentFormat = 1;
    public const string ManifestFile = "manifeste.json";

    /// <summary>Export file name: the time in the name is that of the app time zone (like the audit), not UTC.</summary>
    public static string FileName(DateTimeOffset at, TimeZoneInfo zone) =>
        $"wilco-config-{TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd-HHmm", System.Globalization.CultureInfo.InvariantCulture)}.zip";

    /// <summary>The full database (<c>pg_dump</c> dump, custom format), always encrypted with the export password.</summary>
    public const string DatabaseFile = "base.dump.chiffre";

    private static readonly JsonSerializerOptions _Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>The package, ready to download.</summary>
    /// <remarks><paramref name="encryptedDatabase" />: the database already encrypted (<see cref="ConfigurationCipher.EncryptBytes" />), or null.</remarks>
    public static byte[] Write(ConfigurationManifest manifest, IReadOnlyDictionary<string, JsonObject> parts, byte[]? encryptedDatabase = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(parts);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, ManifestFile, JsonSerializer.Serialize(manifest, _Json));
            foreach (var info in manifest.Parts)
                WriteEntry(zip, info.File, parts[info.Key].ToJsonString(_Json));
            if (encryptedDatabase is not null)
            {
                using var stream = zip.CreateEntry(DatabaseFile, CompressionLevel.NoCompression).Open();
                stream.Write(encryptedDatabase);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Reads a package; <paramref name="maxBytes" /> bounds the decompressed size of each file (booby-trapped package).</summary>
    public static ConfigurationPackageContent Read(byte[] content, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            var manifest = JsonSerializer.Deserialize<ConfigurationManifest>(ReadEntry(zip, ManifestFile, maxBytes), _Json)
                           ?? throw new ConfigurationPackageException("manifeste vide");
            if (manifest.Format != CurrentFormat)
                throw new ConfigurationPackageException($"format {manifest.Format} inconnu");
            var parts = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var info in manifest.Parts.Where(p => ConfigurationParts.All.Contains(p.Key)))
                parts[info.Key] = JsonNode.Parse(ReadEntry(zip, ConfigurationParts.FileOf(info.Key), maxBytes)) as JsonObject
                                  ?? throw new ConfigurationPackageException($"{info.File} illisible");
            byte[]? database = null;
            if (manifest.DatabaseBytes > 0)
            {
                var entry = zip.GetEntry(DatabaseFile) ?? throw new ConfigurationPackageException($"{DatabaseFile} absent");
                if (entry.Length > maxBytes)
                    throw new ConfigurationPackageException($"{DatabaseFile} trop gros");
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                database = buffer.ToArray();
            }

            return new ConfigurationPackageContent(manifest, parts, database);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or NotSupportedException)
        {
            throw new ConfigurationPackageException(ex.Message);
        }
    }

    /// <summary>
    ///     Is the table read at import? Only if the part carries it: a file from before this table (Docker hosts
    ///     in "Datacenters") empties nothing in "Replace". A table that makes no sense without its secret (private SSH key) is never
    ///     read from a file without secrets.
    /// </summary>
    public static bool Imports(JsonObject part, string table, bool secretsOnly, bool secretsExcluded) =>
        part.ContainsKey(table) && !(secretsOnly && secretsExcluded);

    /// <summary>Rows of a table of a part (empty if the table is not there).</summary>
    public static IReadOnlyList<JsonObject> Rows(JsonObject part, string table) =>
        part.TryGetPropertyValue(table, out var node) && node is JsonArray rows ? [.. rows.OfType<JsonObject>()] : [];

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    private static string ReadEntry(ZipArchive zip, string name, long maxBytes)
    {
        var entry = zip.GetEntry(name) ?? throw new ConfigurationPackageException($"{name} absent");
        if (entry.Length > maxBytes)
            throw new ConfigurationPackageException($"{name} trop gros");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

/// <summary>
///     Encryption of the secrets of an export with the export password: AES-256 key derived by PBKDF2-SHA256 (salt and iterations in the
///     manifest), each value encrypted with AES-GCM with its own nonce. The password is never stored.
/// </summary>
public sealed class ConfigurationCipher
{
    /// <summary>Default iterations (OWASP recommendation for PBKDF2-SHA256).</summary>
    public const int DefaultIterations = 600_000;

    /// <summary>Prefix of an encrypted value in an exported file.</summary>
    public const string Prefix = "wilco-enc:v1:";

    private const string CheckText = "wilco-configuration";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _Key;

    private ConfigurationCipher(byte[] key) => _Key = key;

    /// <summary>Key derived from the password, the salt and the iterations.</summary>
    public static ConfigurationCipher Derive(string password, byte[] salt, int iterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        return new ConfigurationCipher(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32));
    }

    /// <summary>New random salt, for an export.</summary>
    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(16);

    /// <summary>The manifest witness.</summary>
    public string NewCheck() => Encrypt(CheckText);

    /// <summary>The witness decrypts: the password is the right one.</summary>
    public bool Matches(string? check) => check is not null && TryDecrypt(check, out var text) && text == CheckText;

    public string Encrypt(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return Prefix + Convert.ToBase64String(EncryptBytes(Encoding.UTF8.GetBytes(plaintext)));
    }

    /// <summary>Encrypts binary content (the full database): nonce, tag, then the ciphertext.</summary>
    public byte[] EncryptBytes(ReadOnlySpan<byte> data)
    {
        var output = new byte[NonceSize + TagSize + data.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_Key, TagSize);
        aes.Encrypt(nonce, data, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize));
        return output;
    }

    /// <summary>Decrypts binary content; false if the key is not the right one or if it was modified.</summary>
    public bool TryDecryptBytes(ReadOnlySpan<byte> input, out byte[] data)
    {
        data = [];
        if (input.Length < NonceSize + TagSize)
            return false;
        try
        {
            var plain = new byte[input.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_Key, TagSize);
            aes.Decrypt(input[..NonceSize], input[(NonceSize + TagSize)..], input.Slice(NonceSize, TagSize), plain);
            data = plain;
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Decrypts a value; false if it is not encrypted with this key.</summary>
    public bool TryDecrypt(string value, out string plaintext)
    {
        plaintext = "";
        if (value is null || !value.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        try
        {
            if (!TryDecryptBytes(Convert.FromBase64String(value[Prefix.Length..]), out var data))
                return false;
            plaintext = Encoding.UTF8.GetString(data);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>Outcome of a table or a part at import: added, replaced, unchanged, removed, ignored.</summary>
public sealed record ConfigurationDiff(int Added, int Replaced, int Unchanged, int Removed, int Ignored)
{
    public static ConfigurationDiff Empty { get; } = new(0, 0, 0, 0, 0);

    public static ConfigurationDiff operator +(ConfigurationDiff a, ConfigurationDiff b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return new ConfigurationDiff(a.Added + b.Added, a.Replaced + b.Replaced, a.Unchanged + b.Unchanged, a.Removed + b.Removed, a.Ignored + b.Ignored);
    }

    public ConfigurationDiff Add(ConfigurationDiff other) => this + other;
}

/// <summary>Pure import rules: file version, row-by-row comparison.</summary>
public static class ConfigurationImportRules
{
    /// <summary>Parts whose import writes secrets or rights (Proxmox tokens, SSH keys, accounts and roles): arming required.</summary>
    private static readonly string[] _ArmedParts = [ConfigurationParts.Rights, ConfigurationParts.Datacenters, ConfigurationParts.Integrations];

    /// <summary>
    ///     Export that takes out secrets (encrypted with a password chosen by the caller) or the full database: arming of each datacenter
    ///     and "Permissions and accounts" feature; without them, the node SSH key and the Proxmox tokens would go out without arming.
    /// </summary>
    public static bool ExportGuarded(ConfigurationSecrets secrets, bool database) => database || secrets == ConfigurationSecrets.Encrypted;

    /// <summary>Import that writes rights, datacenters or integrations: arming of each datacenter.</summary>
    public static bool ImportNeedsArming(IEnumerable<string> parts) => parts.Any(p => _ArmedParts.Contains(p, StringComparer.Ordinal));

    /// <summary>Import that writes accounts, roles and assignments: "Permissions and accounts" feature in addition.</summary>
    public static bool ImportNeedsRights(IEnumerable<string> parts) => parts.Contains(ConfigurationParts.Rights, StringComparer.Ordinal);

    /// <summary>First feature of an imported role that is not in the catalog, otherwise null: a forged row does not give an unknown right.</summary>
    public static string? UnknownFunction(IEnumerable<string>? functions) =>
        (functions ?? []).FirstOrDefault(f => !FunctionCatalog.IsKnown(f));

    /// <summary>Acceptable export password: at least <paramref name="minLength" /> characters (rule shared by the API and the Export dialog).</summary>
    public static bool PasswordValid([NotNullWhen(true)] string? password, int minLength) => !string.IsNullOrEmpty(password) && password.Length >= minLength;

    /// <summary>
    ///     Accounts of the file that already exist here under another identifier: same Login (case ignored), different Id. Returns: Id in the
    ///     file → Id here. The login is unique in the database: without this matching, the insert would hit the unique index.
    /// </summary>
    public static IReadOnlyDictionary<string, string> UserIdMap(IEnumerable<(string Id, string Login)> file, IEnumerable<(string Id, string Login)> current)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(current);
        var known = current.ToList();
        var byLogin = known.GroupBy(c => c.Login, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var currentIds = known.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return file.Where(f => !currentIds.Contains(f.Id) && byLogin.ContainsKey(f.Login)).GroupBy(f => f.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => byLogin[g.First().Login], StringComparer.Ordinal);
    }

    /// <summary>Older or equal: accepted (the database migrations are those of the application); newer: refused.</summary>
    public static ConfigurationVersionStatus CompareVersion(string? package, string app)
    {
        if (Parse(package) is not { } file || Parse(app) is not { } current)
            return ConfigurationVersionStatus.Invalid;
        var order = file.Core.CompareTo(current.Core);
        if (order == 0)
            order = ComparePreRelease(file.PreRelease, current.PreRelease);
        return order switch
        {
            0 => ConfigurationVersionStatus.Same,
            < 0 => ConfigurationVersionStatus.Older,
            _ => ConfigurationVersionStatus.Newer
        };
    }

    /// <summary>Pre-releases with equal numbers: a final version comes before its pre-releases; otherwise identifier by identifier (numbers by value, before words).</summary>
    private static int ComparePreRelease(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null ? (right is null ? 0 : 1) : -1;
        var (a, b) = (left.Split('.'), right.Split('.'));
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var numberA = ulong.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x);
            var numberB = ulong.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y);
            var order = numberA && numberB ? x.CompareTo(y) : numberA ? -1 : numberB ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (order != 0)
                return Math.Sign(order);
        }

        return a.Length.CompareTo(b.Length);
    }

    /// <summary>Minimum and maximum PBKDF2 iterations accepted in an export file.</summary>
    public const int MinIterations = 100_000;

    public const int MaxIterations = 10_000_000;

    /// <summary>Iterations within [100 000 ; 10 000 000] and salt in valid base64: a forged file does not make the key derivation run endlessly.</summary>
    public static bool KdfInBounds(int iterations, string? salt) =>
        iterations is >= MinIterations and <= MaxIterations && !string.IsNullOrEmpty(salt) && Convert.TryFromBase64String(salt, new byte[Math.Max(salt.Length, 4)], out _);

    /// <summary>The file can be imported into this version.</summary>
    public static bool Accepts(ConfigurationVersionStatus status) => status is ConfigurationVersionStatus.Same or ConfigurationVersionStatus.Older;

    /// <summary>Confirmation code of a full replacement: six digits drawn from the file content, to retype before the import.</summary>
    public static string ConfirmationCode(ReadOnlySpan<byte> content) =>
        (BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(content)) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>
    ///     Automatic backups to delete: beyond the <paramref name="keep" /> most recent ones, or older than
    ///     <paramref name="days" /> days.
    /// </summary>
    public static IReadOnlyList<string> BackupsToDelete(IEnumerable<(string Name, DateTimeOffset At)> backups, int keep, int days, DateTimeOffset now) =>
    [
        .. backups.OrderByDescending(b => b.At).Select((b, i) => (b.Name, Old: i >= keep || b.At < now.AddDays(-days))).Where(b => b.Old).Select(b => b.Name)
    ];

    /// <summary>
    ///     Compares the rows of the file with those of the database, by key: added (absent), replaced (different), unchanged; in Replace,
    ///     removed (in the database, not in the file). A row without a key or duplicated is ignored. <paramref name="ignored" />: columns not compared
    ///     (excluded secrets, kept in the database).
    /// </summary>
    public static ConfigurationDiff Compare(IReadOnlyDictionary<string, JsonObject> current, IEnumerable<(string? Key, JsonObject Row)> incoming,
        ConfigurationImportMode mode, IReadOnlySet<string>? ignored = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incoming);
        int added = 0, replaced = 0, unchanged = 0, skipped = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, row) in incoming)
        {
            if (key is null || !seen.Add(key))
            {
                skipped++;
                continue;
            }

            if (!current.TryGetValue(key, out var existing))
                added++;
            else if (SameRow(existing, row, ignored))
                unchanged++;
            else
                replaced++;
        }

        var removed = mode == ConfigurationImportMode.Replace ? current.Keys.Count(k => !seen.Contains(k)) : 0;
        return new ConfigurationDiff(added, replaced, unchanged, removed, skipped);
    }

    /// <summary>Columns that change by themselves (last sign-in): never compared, otherwise "replaced" on every export then import.</summary>
    public static IReadOnlySet<string> VolatileColumns { get; } = new HashSet<string>(StringComparer.Ordinal) { "LastLoginAt" };

    /// <summary>Same row, ignored columns aside.</summary>
    public static bool SameRow(JsonObject a, JsonObject b, IReadOnlySet<string>? ignored = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var names = a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(n => ignored is null || !ignored.Contains(n));
        return names.All(n => JsonNode.DeepEquals(a[n], b[n]));
    }

    private static (Version Core, string? PreRelease)? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        // Build metadata ("+…") does not count; the pre-release ("-beta.2") does.
        var withoutBuild = value.Split('+')[0];
        var dash = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        var core = dash < 0 ? withoutBuild : withoutBuild[..dash];
        var pre = dash < 0 || dash == withoutBuild.Length - 1 ? null : withoutBuild[(dash + 1)..];
        return Version.TryParse(core, out var version) ? (Normalize(version), pre) : null;
    }

    // "1.0" and "1.0.0" are the same version.
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
