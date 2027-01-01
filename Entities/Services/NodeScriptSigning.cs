using System.Security.Cryptography;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Signature of the maintenance script: wilco signs every script it sends to "self-update" with its signing key (ECDSA P-256,
///     SHA-256; one per installation, in the vault); the script in place carries the public key and refuses any script not signed
///     by it. ECDSA rather than Ed25519: .NET has no Ed25519, and "openssl dgst -sha256 -verify" reads an ECDSA DER signature on
///     every OpenSSL version of PVE 8/9 and PBS 3/4 (Ed25519 would require "pkeyutl -rawin", OpenSSL 3 only).
///     Frame on standard input: the script (lines ending with "\n"), then a last line <see cref="Marker" /> + the DER signature in
///     base64 of all the preceding bytes. An old script without signature accepts it as is (the line is a comment): the migration
///     to 59 is done through the usual "self-update". Key rotation: not planned (a new key = pasting the command again).
/// </summary>
public static class NodeScriptSigning
{
    /// <summary>Start of the last line: the signature follows.</summary>
    public const string Marker = "# wilco-signature ecdsa-p256-sha256 ";

    /// <summary>Public key as the script carries it: SubjectPublicKeyInfo in base64, one line.</summary>
    public static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    /// <summary>Uncompressed P-256 key: fixed length in base64, and fixed header (algorithm and curve).</summary>
    private const int KeyLength = 124;

    private const string KeyHeader = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE";

    /// <summary>True if the text is an ECDSA P-256 public key in base64 (nothing else goes into the script).</summary>
    public static bool IsKey(string text)
    {
        if (text.Length != KeyLength || !text.StartsWith(KeyHeader, StringComparison.Ordinal) || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')))
            return false;
        try
        {
            using var key = ECDsa.Create();
            var bytes = Convert.FromBase64String(text);
            key.ImportSubjectPublicKeyInfo(bytes, out var read);
            return key.KeySize == 256 && read == bytes.Length;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Frame sent to "self-update": the script ending with "\n", then the signature line.</summary>
    public static string Sign(string script, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(script);
        var body = script.TrimEnd('\n') + "\n";
        var signature = key.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return body + Marker + Convert.ToBase64String(signature) + "\n";
    }

    /// <summary>Check done by the node (same rule): the signed script, or null (no signature, wrong signature, other key).</summary>
    public static string? Verify(string payload, string publicKey)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var text = payload.EndsWith('\n') ? payload[..^1] : payload;
        var cut = text.LastIndexOf('\n');
        if (cut < 0 || !text[(cut + 1)..].StartsWith(Marker, StringComparison.Ordinal) || !IsKey(publicKey))
            return null;
        var body = text[..(cut + 1)];
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            var signature = Convert.FromBase64String(text[(cut + 1 + Marker.Length)..]);
            return key.VerifyData(Encoding.UTF8.GetBytes(body), signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) ? body : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
