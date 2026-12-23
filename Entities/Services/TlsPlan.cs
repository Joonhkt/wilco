using System.Net;

namespace Entities.Services;

/// <summary>HTTPS of the interface: self-signed certificate created at startup, provided one, or TLS terminated by a reverse proxy.</summary>
public enum TlsMode
{
    /// <summary>Self-signed certificate created at first startup, kept in a volume and reused.</summary>
    Auto,

    /// <summary>Provided certificate (PEM or PFX), read again at each startup.</summary>
    File,

    /// <summary>HTTP only: a reverse proxy terminates TLS.</summary>
    Off
}

/// <summary>
///     Rules of the interface HTTPS: mode, certificate names, renewal, fingerprint. Deployment setting (Tls:*), read before any
///     database or API: the durations stay here, not in the settings catalog.
/// </summary>
public static class TlsPlan
{
    /// <summary>HTTP port of the container: redirection to HTTPS (auto and file modes), only port in off mode.</summary>
    public const int HttpPort = 8080;

    /// <summary>HTTPS port of the container (unprivileged: no kernel capability).</summary>
    public const int HttpsPort = 8443;

    /// <summary>Lifetime of a self-signed certificate (ceiling accepted by browsers).</summary>
    public const int ValidityDays = 825;

    /// <summary>A self-signed certificate that expires in less than this delay is recreated at startup.</summary>
    public const int RenewBeforeDays = 30;

    /// <summary>Mode read in Tls:Mode; empty: auto, except in development (off). Unknown value: stop at startup.</summary>
    public static TlsMode ParseMode(string? value, bool isDevelopment) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => isDevelopment ? TlsMode.Off : TlsMode.Auto,
        "auto" => TlsMode.Auto,
        "file" => TlsMode.File,
        "off" => TlsMode.Off,
        _ => throw new InvalidOperationException($"Tls:Mode={value} inconnu : auto, file ou off.")
    };

    /// <summary>
    ///     Names of the self-signed certificate: those of Tls:Names (separated by commas, semicolons or spaces), the host of the public address,
    ///     and localhost; in lowercase, IP addresses written in their canonical form, without duplicates, sorted.
    /// </summary>
    public static IReadOnlyList<string> Names(string? names, string? publicUrl)
    {
        var all = (names ?? "").Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (Uri.TryCreate(publicUrl?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            all.Add(uri.Host);
        all.Add("localhost");
        return all.Select(Normalize).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Names of a new self-signed certificate, or null: the existing one is kept (never redone for the default names). Kept as long as it
    ///     does not expire within 30 days and carries all the wanted names; "localhost" alone (names not yet known or not set) takes over
    ///     its names, even at expiry.
    /// </summary>
    public static IReadOnlyList<string>? RenewalNames(DateTimeOffset notAfter, IReadOnlyList<string> currentNames, IReadOnlyList<string> wantedNames,
        DateTimeOffset now)
    {
        var target = NamesAtStartup(currentNames, wantedNames);
        if (notAfter - now < TimeSpan.FromDays(RenewBeforeDays))
            return target;
        var current = currentNames.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        return target.Select(Normalize).All(current.Contains) ? null : target;
    }

    /// <summary>
    ///     Names to aim for at startup: the configured names are read from the API later, "localhost" alone means "not yet known" and does not replace
    ///     the names of an existing certificate, even at its renewal.
    /// </summary>
    public static IReadOnlyList<string> NamesAtStartup(IReadOnlyList<string> currentNames, IReadOnlyList<string> wantedNames) =>
        currentNames.Count > 0 && wantedNames.Select(Normalize).All(n => n == "localhost") ? currentNames : wantedNames;

    /// <summary>HSTS sent except with a self-signed certificate: the browser would no longer let the certificate warning be bypassed.</summary>
    public static bool UseHsts(TlsMode mode) => mode != TlsMode.Auto;

    /// <summary>
    /// On the HTTP port, an API or MCP request, or one that carries a token, is refused (400) instead of being redirected:
    /// a client that follows the redirection would send the token again. /health stays redirected as before.
    /// </summary>
    public static bool RefusesPlainHttp(string path, bool hasAuthorization)
    {
        var p = path.AsSpan();
        if (p.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
            return false;
        return hasAuthorization || IsUnder(p, "/api") || IsUnder(p, "/mcp");

        static bool IsUnder(ReadOnlySpan<char> path, string prefix) =>
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (path.Length == prefix.Length || path[prefix.Length] == '/');
    }

    /// <summary>The HTTP port only redirects to HTTPS when the interface carries TLS itself.</summary>
    public static bool ServesHttps(TlsMode mode) => mode != TlsMode.Off;

    /// <summary>SHA-256 fingerprint in browser format (bytes in uppercase hexadecimal separated by ":").</summary>
    public static string FormatFingerprint(ReadOnlySpan<byte> sha256) => string.Join(':', Convert.ToHexString(sha256).Chunk(2).Select(c => new string(c)));

    private static string Normalize(string name)
    {
        var trimmed = name.Trim().Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var ip) ? ip.ToString() : trimmed.TrimEnd('.').ToLowerInvariant();
    }
}
