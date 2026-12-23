using System.Net;

namespace Entities.Services;

/// <summary>
///     Origins allowed for a browser WebSocket (Blazor circuit, consoles): the public address, each name or address of the certificate
///     on the published HTTPS port(s) (wilco is often reached by its IP), plus the explicit list of <c>Security:WebSocketOrigins</c>.
///     Never "*" by default. Pure core, tested. Without an Origin header (non-browser): allowed, the session is still required.
/// </summary>
public static class WebSocketOriginRules
{
    /// <summary>True if the origin is allowed; without a public address, without a name and without a list, the default check (same host) decides.</summary>
    public static bool Allowed(string? origin, string? publicUrl, IEnumerable<string> tlsNames, IEnumerable<int> httpsPorts, string? extraOrigins)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return true;
        var extras = (extraOrigins ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (extras.Contains("*"))
            return true;
        var names = tlsNames.Select(n => HostKey(n)).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
        var ports = httpsPorts.ToHashSet();
        var explicitOrigins = extras.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (OriginOf(publicUrl) is { } own)
            explicitOrigins.Add(own);
        // No address, name or list: the default check (same host) decides.
        if (explicitOrigins.Count == 0 && names.Count == 0)
            return true;
        if (explicitOrigins.Contains(Normalize(origin)))
            return true;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var from) || from.Scheme != "https")
            return false;
        return names.Contains(HostKey(from.Host)) && ports.Contains(from.Port);
    }

    public static string? OriginOf(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.GetLeftPart(UriPartial.Authority).TrimEnd('/') : null;

    private static string Normalize(string value) => OriginOf(value) ?? value.Trim().TrimEnd('/');

    private static string HostKey(string host)
    {
        var h = host.Trim().Trim('[', ']');
        return IPAddress.TryParse(h, out var ip) ? ip.ToString() : h.ToLowerInvariant();
    }
}
