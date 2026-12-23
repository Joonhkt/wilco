namespace Entities.Services;

/// <summary>
///     Origin of a browser WebSocket connection (consoles, terminals): only wilco's own page can open it (protection
///     against hijacking by another site, CSWSH). Pure core, tested. No Origin header (non-browser client): accepted, the
///     session cookie is still required.
/// </summary>
public static class WebSocketOrigin
{
    /// <summary>
    ///     Does the origin ("https://wilco.example.org") target the request host ("wilco.example.org", "198.51.100.2:8080")? The
    ///     scheme is not compared (TLS terminated by the reverse proxy); a missing port means the default port.
    /// </summary>
    public static bool Allows(string? origin, string? host)
    {
        if (string.IsNullOrEmpty(origin))
            return true;
        if (string.IsNullOrEmpty(host) || !Uri.TryCreate(origin, UriKind.Absolute, out var from) || from.Scheme is not ("http" or "https"))
            return false;
        if (!Uri.TryCreate("http://" + host, UriKind.Absolute, out var to))
            return false;
        int? fromPort = from.IsDefaultPort ? null : from.Port;
        int? toPort = host.EndsWith(':' + to.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) && to.Port is not (80 or 443)
            ? to.Port
            : null;
        return string.Equals(from.Host, to.Host, StringComparison.OrdinalIgnoreCase) && fromPort == toPort;
    }
}
