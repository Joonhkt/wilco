using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Entities.Services;

/// <summary>
///     TOTP of root@pam set by the "Add a node" assistant (pure core, tested): random 20-byte secret in base32 (RFC 4648, without "="),
///     otpauth:// address read by authenticator apps (SHA-1, 6 digits, 30 s, like Proxmox), current code (RFC 6238). The secret only exists
///     in the open window: never kept or written by the application.
/// </summary>
public static class TotpRules
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>Period of a code, in seconds.</summary>
    public const int Period = 30;

    /// <summary>New secret: 20 random bytes, in base32.</summary>
    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    /// <summary>RFC 4648 base32, uppercase, without "=".</summary>
    public static string Base32(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
            text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    /// <summary>Bytes of a base32 secret (upper or lower case, spaces and "=" ignored); null if it is not one.</summary>
    public static byte[]? FromBase32(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in secret.ToUpperInvariant())
        {
            if (c is ' ' or '=')
                continue;
            var value = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
                return null;
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return bytes.Count == 0 ? null : [.. bytes];
    }

    /// <summary>otpauth:// address of a secret: "issuer:account", secret, issuer, SHA-1, 6 digits, 30 s.</summary>
    public static string Uri(string issuer, string account, string secret)
    {
        var label = $"{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(account)}";
        return $"otpauth://totp/{label}?secret={secret}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={Period}";
    }

    /// <summary>Base32 secret of an otpauth:// address ("secret" parameter); null without it.</summary>
    public static string? SecretOf(string? uri)
    {
        var at = uri?.IndexOf('?', StringComparison.Ordinal) ?? -1;
        if (uri is null || at < 0)
            return null;
        foreach (var pair in uri[(at + 1)..].Split('&'))
        {
            if (pair.StartsWith("secret=", StringComparison.Ordinal) && pair.Length > 7)
                return System.Uri.UnescapeDataString(pair[7..]);
        }

        return null;
    }

    /// <summary>Current code (RFC 6238, HMAC-SHA1, 6 digits); null if the secret is not base32.</summary>
    [SuppressMessage("Security", "CA5350", Justification = "HMAC-SHA1 est l'algorithme des TOTP (RFC 6238), celui de Proxmox et des applications.")]
    public static string? Code(string secret, DateTimeOffset at)
    {
        if (FromBase32(secret) is not { } key)
            return null;
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, at.ToUnixTimeSeconds() / Period);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counter, hash);
        var offset = hash[^1] & 0x0F;
        var value = (BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & 0x7FFFFFFF) % 1_000_000;
        return value.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>The typed code is that of the current, previous or next period (phone clock drift).</summary>
    public static bool Accepts(string secret, string? code, DateTimeOffset now) =>
        code is { Length: 6 } typed && new[] { -Period, 0, Period }.Any(shift => Code(secret, now.AddSeconds(shift)) == typed);
}
