using System.Net;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Address of wilco for passkeys (<c>securite.zone.passkey-adresse</c>): WebAuthn only binds a passkey to a domain name served
///     over HTTPS; an IP, http or a name without a dot gave a passkey bound to fail.
/// </summary>
public static class PasskeyOriginRules
{
    /// <summary>
    ///     Null if the address is suitable: empty (passkeys disabled), or https, a host that is not an IP and contains a dot, without path
    ///     or query (port allowed); otherwise the refusal message.
    /// </summary>
    public static string? Error(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
            return null;
        var valid = Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttps
                    && uri.HostNameType == UriHostNameType.Dns
                    && !IPAddress.TryParse(uri.Host, out _)
                    && uri.Host.Contains('.', StringComparison.Ordinal)
                    && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0
                    && uri.UserInfo.Length == 0;
        return valid ? null : Messages.Error_Setting_PasskeyOrigin;
    }
}
