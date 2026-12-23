using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Encryption of the backups of a PBS storage (pure core, shared by front and API): key read (proxmox-backup-client, without
///     passphrase), master key (public PEM), fields of POST /storage (<c>encryption-key</c>, <c>master-pubkey</c>), key returned by Proxmox after
///     "autogen", and "encrypted" state of a backup (<c>encrypted</c> field of a storage content: the fingerprint, or "1"). The key
///     is never in an audit text or a log.
/// </summary>
public static partial class PbsEncryptionRules
{
    /// <summary>Value of <c>encryption-key</c> that asks Proxmox to create the key.</summary>
    public const string Autogen = "autogen";

    /// <summary>Maximum size of a PEM key (an RSA 4096-bit key makes less than 1 KB).</summary>
    private const int MaxPem = 8192;

    /// <summary>Backup encrypted according to Proxmox: its fingerprint, or "1"; empty or absent: in clear.</summary>
    public static bool IsEncrypted(string? encrypted) => !string.IsNullOrWhiteSpace(encrypted) && encrypted.Trim() != "0";

    /// <summary><c>encrypted</c> field of a storage content as Proxmox returns it (text, sometimes number); null if it says "in clear".</summary>
    public static string? EncryptedValue(JsonElement? value) =>
        value is not { } v ? null
        : v.ValueKind == JsonValueKind.String && IsEncrypted(v.GetString()) ? v.GetString()!.Trim()
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n != 0 ? "1"
        : null;

    /// <summary>
    ///     Snapshot read on the PBS: encrypted if it carries a fingerprint, or if one of its files is in "encrypt" ("1": key without known
    ///     fingerprint); "sign-only" is not encrypted. Null: in clear.
    /// </summary>
    public static string? SnapshotEncrypted(string? fingerprint, IEnumerable<string?>? cryptModes) =>
        Fingerprint(fingerprint) ?? ((cryptModes ?? []).Any(m => m == "encrypt") ? "1" : null);

    /// <summary>Fingerprint of a key ("4c:9a:e1:…", in lowercase); null for "1" or a text that is not one.</summary>
    public static string? Fingerprint(string? value) =>
        value is not null && FingerprintRegex().IsMatch(value.Trim()) ? value.Trim().ToLowerInvariant() : null;

    /// <summary>Short form of a fingerprint, as Proxmox displays it: the first 8 bytes.</summary>
    public static string Short(string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        var parts = fingerprint.Split(':');
        return parts.Length <= 8 ? fingerprint : string.Join(':', parts.Take(8));
    }

    /// <summary>
    ///     Pasted key: JSON object of proxmox-backup-client, "kdf" null (Proxmox cannot type a passphrase) and "data" of 32
    ///     bytes; the error (short message), otherwise the fingerprint it carries (null if it carries none).
    /// </summary>
    public static (string? Error, string? Fingerprint) ReadKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxPem)
            return (Messages.PbsEncryption_KeyInvalid, null);
        try
        {
            using var doc = JsonDocument.Parse(text.Trim());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (Messages.PbsEncryption_KeyInvalid, null);
            if (root.TryGetProperty("kdf", out var kdf) && kdf.ValueKind != JsonValueKind.Null)
                return (Messages.PbsEncryption_KeyPassphrase, null);
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.String
                || !Convert.TryFromBase64String(data.GetString() ?? "", new byte[64], out var length) || length != 32)
                return (Messages.PbsEncryption_KeyInvalid, null);
            var fingerprint = root.TryGetProperty("fingerprint", out var f) && f.ValueKind == JsonValueKind.String ? Fingerprint(f.GetString()) : null;
            return (null, fingerprint);
        }
        catch (JsonException)
        {
            return (Messages.PbsEncryption_KeyInvalid, null);
        }
    }

    /// <summary>Master key: empty (optional), or a PEM public key; a private key is refused (it stays with the client).</summary>
    public static string? MasterKey(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
            return null;
        var match = PemRegex().Match(pem.Trim());
        return pem.Length <= MaxPem && match.Success && Convert.TryFromBase64String(TextRules.Spaces().Replace(match.Groups["body"].Value, ""), new byte[MaxPem], out _)
            ? null
            : Messages.PbsEncryption_MasterInvalid;
    }

    /// <summary>Master key as Proxmox expects it: the PEM encoded in base64.</summary>
    public static string MasterKeyParam(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(pem.Trim().Replace("\r\n", "\n", StringComparison.Ordinal) + "\n"));
    }

    /// <summary>Invalid requested encryption (null: valid). "None" sends nothing: what remains in the fields is not read.</summary>
    public static string? Validate(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type != StorageAddType.Pbs || request.Encryption == PbsEncryptionMode.None)
            return null;
        // Any mode other than "Generate" (unknown value included) requires a readable key.
        if (request.Encryption != PbsEncryptionMode.Generate && ReadKey(request.EncryptionKey).Error is { } key)
            return key;
        return MasterKey(request.MasterPubKey);
    }

    /// <summary>Encryption fields of POST /storage: nothing without encryption; "autogen" or the pasted key; the master key if given.</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type != StorageAddType.Pbs || request.Encryption == PbsEncryptionMode.None)
            return [];
        var form = new List<KeyValuePair<string, string?>>
        {
            new("encryption-key", request.Encryption == PbsEncryptionMode.Generate ? Autogen : request.EncryptionKey?.Trim())
        };
        if (!string.IsNullOrWhiteSpace(request.MasterPubKey))
            form.Add(new("master-pubkey", MasterKeyParam(request.MasterPubKey)));
        return form;
    }

    /// <summary>Key created by Proxmox ("autogen") in the response of POST /storage: <c>config.encryption-key</c>; null if absent.</summary>
    public static string? GeneratedKey(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object
        && config.TryGetProperty("encryption-key", out var key)
            ? key.ValueKind switch
            {
                JsonValueKind.String => key.GetString(),
                JsonValueKind.Object => key.GetRawText(),
                _ => null
            }
            : null;

    /// <summary>The encryption, in plain words for the job title and the audit: never the key; empty without encryption.</summary>
    public static string Describe(StorageAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type != StorageAddType.Pbs || request.Encryption == PbsEncryptionMode.None)
            return "";
        var how = request.Encryption == PbsEncryptionMode.Generate ? Messages.PbsEncryption_Generated : Messages.PbsEncryption_Pasted;
        return string.IsNullOrWhiteSpace(request.MasterPubKey) ? how : $"{how}, {Messages.PbsEncryption_Master}";
    }

    [GeneratedRegex("^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){7,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex FingerprintRegex();

    [GeneratedRegex(@"^-----BEGIN (RSA )?PUBLIC KEY-----(?<body>[A-Za-z0-9+/=\s]+)-----END (RSA )?PUBLIC KEY-----$", RegexOptions.CultureInvariant)]
    private static partial Regex PemRegex();
}
