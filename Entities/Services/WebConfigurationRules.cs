using System.Net;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Settings;

namespace Entities.Services;

/// <summary>UI configuration in force: what it serves (HTTPS or not), whom it trusts (proxies), under which names.</summary>
/// <param name="PublicUrl">Application address (host added to the certificate names), null if none.</param>
/// <param name="TrustedProxies">Trusted proxies (addresses or networks, commas); empty: loopback only.</param>
/// <param name="Tls">HTTPS mode: auto (wilco certificate), off (TLS proxy in front), file (certificate provided at installation, or old certificate by path).</param>
/// <param name="CertificateNames">Names wanted in the self-signed certificate (always localhost).</param>
/// <param name="LegacyKeys">Old variables read for lack of a setting (compatibility, one version).</param>
public sealed record WebConfiguration(string? PublicUrl, string TrustedProxies, TlsMode Tls, IReadOnlyList<string> CertificateNames,
    IReadOnlyList<string> LegacyKeys)
{
    public bool ServesHttps => TlsPlan.ServesHttps(Tls);

    public bool UseHsts => ServesHttps && TlsPlan.UseHsts(Tls);
}

/// <summary>
///     UI without .env: the configuration comes from the API (settings of Settings › Security), reloaded live.
///     <para>
///         Compatibility: the old variables of the UI (<see cref="LegacyKeys" />) serve as a fallback when the setting is empty
///         (or at its default, for the HTTPS mode); never above a setting made in the application.
///     </para>
/// </summary>
public static partial class WebConfigurationRules
{
    public const string LegacyTrustedProxies = "ForwardedHeaders:TrustedProxies";
    public const string LegacyTlsMode = "Tls:Mode";
    public const string LegacyTlsNames = "Tls:Names";
    public const string LegacyPublicUrl = "Tls:PublicUrl";

    /// <summary>Former variables of the interface (TRUSTED_PROXIES, TLS_MODE, TLS_NAMES, PUBLIC_URL) read as a fallback.</summary>
    public static readonly IReadOnlyList<string> LegacyKeys = [LegacyTrustedProxies, LegacyTlsMode, LegacyTlsNames, LegacyPublicUrl];

    /// <summary>
    ///     Configuration in force. <paramref name="fromApi" /> null: API not read yet (startup), only the old variables and the defaults
    ///     count. The "file" mode comes from the setting (certificate stored by the assistant, <c>fourni.pfx</c>) or from the old variable
    ///     (TLS_CERTIFICATE, path): the latter takes precedence. Unknown mode: stop.
    /// </summary>
    public static WebConfiguration Resolve(WebConfigurationDto? fromApi, Func<string, string?> legacy, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        var used = new List<string>();

        string? Pick(string? setting, string key)
        {
            if (!string.IsNullOrWhiteSpace(setting))
                return setting.Trim();
            if (legacy(key) is { } old && !string.IsNullOrWhiteSpace(old))
            {
                used.Add(key);
                return old.Trim();
            }

            return null;
        }

        var legacyMode = legacy(LegacyTlsMode) is { } m && !string.IsNullOrWhiteSpace(m) ? TlsPlan.ParseMode(m, isDevelopment) : (TlsMode?)null;
        var apiMode = fromApi?.HttpsMode.Trim().ToLowerInvariant() switch
        {
            SecuritySettings.HttpsProxy => TlsMode.Off,
            SecuritySettings.HttpsWilco => TlsMode.Auto,
            SecuritySettings.HttpsFile => TlsMode.File,
            _ => (TlsMode?)null
        };
        TlsMode mode;
        if (isDevelopment && legacyMode is null)
        {
            // Development workstation: launchSettings addresses, no HTTPS for the UI, whatever the setting.
            mode = TlsMode.Off;
        }
        else if (legacyMode == TlsMode.File || (legacyMode is not null && apiMode is null or TlsMode.Auto))
        {
            // Setting absent or left at its default (auto): the old variable still says what the installation was serving.
            mode = legacyMode!.Value;
            if (apiMode != legacyMode)
                used.Add(LegacyTlsMode);
        }
        else
        {
            mode = apiMode ?? TlsPlan.ParseMode(null, isDevelopment);
        }

        var publicUrl = Pick(fromApi?.PublicUrl, LegacyPublicUrl);
        var proxies = Pick(fromApi?.TrustedProxies, LegacyTrustedProxies) ?? "";
        var names = Pick(fromApi?.CertificateNames, LegacyTlsNames);
        return new WebConfiguration(publicUrl, proxies, mode, TlsPlan.Names(names, publicUrl), used);
    }

    /// <summary>First certificate name refused (neither IP address nor DNS name), null if all pass: a wrong name would make its creation fail.</summary>
    public static string? CertificateNamesError(string? names) =>
        (names ?? "").Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(n => !IPAddress.TryParse(n, out _) && !DnsName().IsMatch(n));

    [GeneratedRegex(@"^(?=.{1,253}\z)(\*\.)?([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z")]
    private static partial Regex DnsName();
}
