using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>
///     Input of a site written by wilco on a reverse proxy, shared by the UI and the API (which always revalidates). Everything that
///     goes into a proxy file has a closed alphabet: lowercase domain names, IPv4:port, Traefik/HAProxy names, site key;
///     no free text reaches the file or the SSH command.
/// </summary>
public static partial class ReverseProxySiteValidator
{
    public const int MaxHosts = 10;
    public const int MaxMiddlewares = 10;
    public const int HostMax = 253;

    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]([a-z0-9-]{0,61}[a-z0-9])?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostName();
    /// <summary>Byte of an IPv4 address: 0 to 255, without a leading zero.</summary>
    private const string Octet = "(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])";

    /// <summary>
    ///     Target of a site (IPv4:port), as an ERE read identically by .NET and by awk (HAProxy root script,
    ///     <c>ReverseProxyEditRules.HaproxyServerLine</c>): bytes 0 to 255 without a leading zero, first byte from 1 to 223 except 127
    ///     (neither 0.0.0.0/8, nor the loopback, nor multicast, nor 240/4 and broadcast), nor 169.254/16 (link-local); port 1 to 65535
    ///     without a leading zero. [0-9] and not \d (digits of other scripts); no "{n}" (old mawk).
    /// </summary>
    public const string TargetPattern =
        "(([1-9]|[1-9][0-9]|1[01][0-9]|12[0-689]|1[3-5][0-9]|16[0-8]|1[7-9][0-9]|2[01][0-9]|22[0-3])[.]" + Octet + "|169[.](25[0-35]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9]))" +
        "[.]" + Octet + "[.]" + Octet + ":(6553[0-5]|655[0-2][0-9]|65[0-4][0-9][0-9]|6[0-4][0-9][0-9][0-9]|[1-5][0-9][0-9][0-9][0-9]|[1-9][0-9]?[0-9]?[0-9]?)";

    [GeneratedRegex("^(" + TargetPattern + ")\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Target();

    /// <summary>Entry point, resolver, middleware, frontend: letters, digits, ". _ -", an optional provider as "@…".</summary>
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,62}(@[A-Za-z0-9-]{1,30})?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProxyName();

    /// <summary>
    ///     Maximum length of a site key (first name): its temporary file on the proxy (".wilco-site-&lt;clé&gt;.yml.tmp") stays
    ///     under the 255 bytes of a file name; same bound in the root script (<c>ReverseProxyAgentRules.TraefikHelper</c>).
    /// </summary>
    public const int SiteKeyMax = 200;

    /// <summary>Key of a site written by wilco: the first name, "." turned into "_" (status_example_com), <see cref="SiteKeyMax" /> characters at most.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,199}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SiteKey();

    public static bool IsHost(string? host) => host is { Length: > 0 and <= HostMax } && HostName().IsMatch(host);

    public static bool IsName(string? name) => name is { Length: > 0 } && ProxyName().IsMatch(name);

    /// <summary>SSH write account (setting): same alphabet as the read account.</summary>
    public static bool IsSshUser(string? user) => user is { Length: > 0 } && RegexPatterns.SshUser().IsMatch(user);

    public static bool IsSiteKey(string? site) => site is { Length: > 0 } && SiteKey().IsMatch(site);

    /// <summary>Reachable IPv4:port (<see cref="TargetPattern" />): same rule as the HAProxy root script for the "server" line.</summary>
    public static bool IsTarget(string? target) => target is not null && Target().IsMatch(target);

    /// <summary>Lowercase names, without spaces or duplicates, in the typed order.</summary>
    public static IReadOnlyList<string> Hosts(IEnumerable<string>? hosts) =>
        (hosts ?? []).Select(h => (h ?? "").Trim().TrimEnd('.').ToLowerInvariant()).Where(h => h.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    public const int MaxBatch = 50;

    /// <summary>Bulk action: remove or change the target, 1 to 50 valid site keys, one IPv4:port target for a change.</summary>
    public static string? ValidateBatch(ReverseProxySiteBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Change is not (ReverseProxySiteChange.Remove or ReverseProxySiteChange.Edit) || request.Sites is null || request.Sites.Count is 0 or > MaxBatch
            || request.Sites.Any(s => !IsSiteKey(s)))
            return Messages.Validation_ProxySite_Invalid;
        return request.Change == ReverseProxySiteChange.Edit && !IsTarget(request.Target?.Trim()) ? Messages.Validation_ProxySite_Target : null;
    }

    /// <summary>Error message of the input, or null. Removing only requires the site key.</summary>
    public static string? Validate(ReverseProxySiteRequest request, ReverseProxyKind kind)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Lists set to null (JSON "null"): refused here, otherwise a 500 error further on.
        if (!Enum.IsDefined(request.Change) || !Enum.IsDefined(request.Tls) || request.Middlewares is null)
            return Messages.Validation_ProxySite_Invalid;
        if (request.Change != ReverseProxySiteChange.Add && !IsSiteKey(request.Site))
            return Messages.Validation_ProxySite_Invalid;
        if (request.Change == ReverseProxySiteChange.Remove)
            return null;
        var hosts = Hosts(request.Hosts);
        if (hosts.Count == 0 || hosts.Count > MaxHosts || hosts.Any(h => !IsHost(h)))
            return Messages.Validation_ProxySite_Host;
        if (request.Change == ReverseProxySiteChange.Add && Services.ReverseProxyEditRules.SiteKey(hosts[0]).Length > SiteKeyMax)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_ProxySite_HostTooLong, SiteKeyMax);
        if (!IsTarget(request.Target?.Trim()))
            return Messages.Validation_ProxySite_Target;
        if (!IsName(request.EntryPoint))
            return Messages.Validation_ProxySite_EntryPoint;
        if (kind == ReverseProxyKind.Traefik && request.Tls == ReverseProxySiteTls.Resolver && !IsName(request.CertResolver))
            return Messages.Validation_ProxySite_Certificate;
        if (kind == ReverseProxyKind.HaProxy && request.Tls == ReverseProxySiteTls.Resolver)
            return Messages.Validation_ProxySite_Certificate;
        if (request.Middlewares.Count > MaxMiddlewares || request.Middlewares.Any(m => !IsName(m)) || (kind == ReverseProxyKind.HaProxy && request.Middlewares.Count > 0))
            return Messages.Validation_ProxySite_Middleware;
        return null;
    }
}
