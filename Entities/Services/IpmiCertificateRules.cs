using System.Security.Cryptography;

namespace Entities.Services;

/// <summary>Fingerprint of the certificate of an IPMI: retained at first contact, compared at each connection before any sending of the password.</summary>
public static class IpmiCertificateRules
{
    /// <summary>SHA-256 fingerprint of the certificate (DER), in uppercase hexadecimal separated by ":" (95 characters).</summary>
    public static string Fingerprint(ReadOnlySpan<byte> der) => Convert.ToHexString(SHA256.HashData(der)).Chunk(2).Select(c => new string(c)).Aggregate((a, b) => $"{a}:{b}");

    /// <summary>Same fingerprint, ignoring case and separators.</summary>
    public static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    /// <summary>
    ///     Certificate accepted during the TLS handshake: retained fingerprint (if there is one) identical to the presented one, and certificate
    ///     recognized by the system or internal certificate allowed by the Settings. Without a presented fingerprint and with a retained one: refused.
    /// </summary>
    public static bool Accepts(string? pinned, string? presented, bool trusted, bool acceptInternal) =>
        (pinned is null || Same(pinned, presented)) && (trusted || acceptInternal);

    /// <summary>Presented fingerprint different from the retained one: the connection was refused for this reason.</summary>
    public static bool Changed(string? pinned, string? presented) => pinned is not null && presented is not null && !Same(pinned, presented);

    /// <summary>
    ///     Successful reading of a registered IPMI with the retained certificate: a foreign certificate noted before (impostor gone, temporary
    ///     replacement) is no longer presented and is cleared, otherwise the point would stay critical and "Accept" would pin an outdated certificate.
    /// </summary>
    public static bool ClearsPresented(string? pinned, string? presented, bool remember) => remember && pinned is not null && Same(pinned, presented);

    /// <summary>
    ///     Another presented certificate is noted for Health: by a reading of a registered IPMI, and by the Health probe, otherwise
    ///     "Management card unreachable" would hide the "Certificate changed" point and its action; not by "Test" (the error is shown there).
    /// </summary>
    public static bool NotesChange(bool remember, bool noteChange) => remember || noteChange;

    /// <summary>Fingerprint on two lines of 16 bytes, as on the node page.</summary>
    public static IReadOnlyList<string> Lines(string fingerprint) =>
        fingerprint.Length > 48 ? [fingerprint[..47], fingerprint[48..]] : [fingerprint];

    /// <summary>
    ///     Fingerprint on two lines of bytes, each one marked if it differs from the byte of the same rank in <paramref name="against" /> (side-by-side
    ///     comparison of the "Accept the new certificate" window). Shorter fingerprint opposite: the missing bytes count as different.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<FingerprintOctet>> OctetLines(string fingerprint, string against)
    {
        var other = against.Split(':', StringSplitOptions.RemoveEmptyEntries);
        var octets = fingerprint.Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select((text, i) => new FingerprintOctet(text, i >= other.Length || !string.Equals(text, other[i], StringComparison.OrdinalIgnoreCase))).ToList();
        return [.. octets.Chunk(16).Select(line => (IReadOnlyList<FingerprintOctet>)[.. line])];
    }

    private static string Normalize(string value) => value.Replace(":", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
}

/// <summary>A byte of a fingerprint, with whether it differs from the other fingerprint.</summary>
public sealed record FingerprintOctet(string Text, bool Differs);
