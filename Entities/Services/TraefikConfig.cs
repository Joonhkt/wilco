using System.Text.Json;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Routes read from the Traefik API, and whether an ACME resolver (Let's Encrypt) issues their certificates.</summary>
public sealed record TraefikReading(IReadOnlyList<ProxyRoute> Routes, bool LetsEncrypt);

/// <summary>
///     Reading of the Traefik API (pure core): GET /api/http/routers (Host(`…`) rule, service, tls.certResolver) and GET /api/http/services
///     (loadBalancer.servers[].url, weighted services). Routers to an internal service (dashboard, redirection) and those that do not
///     filter on a name give no site; a disabled router (configuration error) does not either.
/// </summary>
public static partial class TraefikConfig
{
    // A Host(…) call whose arguments are all between backquotes or double quotes: a parenthesis inside an argument (HostRegexp) does not end it.
    [GeneratedRegex(@"\bHost(?:Regexp|SNI|Header)?\s*\(((?:\s*(?:`[^`]*`|""[^""]*"")\s*,?)*)\)")]
    private static partial Regex HostRule();

    [GeneratedRegex("`([^`]*)`|\"([^\"]*)\"")]
    private static partial Regex Argument();

    /// <summary>Routes of the HTTP routers, without duplicates (same name, same service: entrypoints 80 and 443), in API order.</summary>
    public static TraefikReading Parse(string? routersJson, string? servicesJson)
    {
        var services = Services(servicesJson);
        var routes = new List<ProxyRoute>();
        var letsEncrypt = false;
        using var routers = JsonDocument.Parse(string.IsNullOrWhiteSpace(routersJson) ? "[]" : routersJson);
        foreach (var router in Items(routers.RootElement))
        {
            if (JsonRead.Str(router, "status") == "disabled")
                continue;
            var service = JsonRead.Str(router, "service") ?? "";
            var provider = JsonRead.Str(router, "provider");
            if (!service.Contains('@', StringComparison.Ordinal) && provider is { Length: > 0 })
                service = $"{service}@{provider}";
            if (service.Length == 0 || service.EndsWith("@internal", StringComparison.Ordinal))
                continue;
            var hosts = Hosts(JsonRead.Str(router, "rule"));
            if (hosts.Count == 0)
                continue;
            var secure = router.TryGetProperty("tls", out var tls) && tls.ValueKind == JsonValueKind.Object;
            if (secure && JsonRead.Str(tls, "certResolver") is { Length: > 0 })
                letsEncrypt = true;
            var targets = Targets(services, service, 0);
            routes.AddRange(hosts.Select(h => new ProxyRoute(h, ServiceName(service), targets, secure)));
        }

        // Same name and same service on several routers (entrypoints 80 and 443): HTTPS as soon as one of them has TLS.
        return new TraefikReading([.. routes.GroupBy(r => (r.Host, r.Service)).Select(g => g.First() with { Tls = g.Any(r => r.Tls) })], letsEncrypt);
    }

    /// <summary>Names of a rule: Host(`a`, `b`) || Host(`c`), lowercased; HostRegexp kept as is; a negated name (!Host(`b`), !(…)) is not one.</summary>
    public static IReadOnlyList<string> Hosts(string? rule) =>
        rule is null
            ? []
            : HostRule().Matches(WithoutNegations(rule)).SelectMany(m => Argument().Matches(m.Groups[1].Value))
                .Select(a => (a.Groups[1].Success ? a.Groups[1].Value : a.Groups[2].Value).Trim().ToLowerInvariant())
                .Where(h => h.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The rule without its negated terms: "!Host(`b`)" or "!( … )" (balanced parentheses, those inside quotes ignored).</summary>
    private static string WithoutNegations(string rule)
    {
        var result = new System.Text.StringBuilder();
        char? quote = null;
        for (var i = 0; i < rule.Length; i++)
        {
            // Inside a quoted argument, "!" ("(?!www)") is part of the text.
            if (quote is { } open)
                quote = rule[i] == open ? null : open;
            else if (rule[i] is '`' or '"')
                quote = rule[i];
            if (quote is not null || rule[i] != '!')
            {
                result.Append(rule[i]);
                continue;
            }

            var at = i + 1;
            while (at < rule.Length && char.IsWhiteSpace(rule[at]))
                at++;
            // The negated term: a call name followed by its parenthesis, or directly a group.
            while (at < rule.Length && char.IsLetter(rule[at]))
                at++;
            while (at < rule.Length && char.IsWhiteSpace(rule[at]))
                at++;
            if (at >= rule.Length || rule[at] != '(')
            {
                result.Append(rule[i]);
                continue;
            }

            i = EndOfGroup(rule, at);
        }

        return result.ToString();
    }

    /// <summary>Position of the closing parenthesis of the group opened at <paramref name="open" /> (end of text if it is missing).</summary>
    private static int EndOfGroup(string text, int open)
    {
        var depth = 0;
        char? quote = null;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } q)
                quote = c == q ? null : q;
            else if (c is '`' or '"')
                quote = c;
            else if (c == '(')
                depth++;
            else if (c == ')' && --depth == 0)
                return i;
        }

        return text.Length - 1;
    }

    /// <summary>Server of a service URL (http://10.0.42.54:3000): "10.0.42.54:3000", default port of the scheme if missing.</summary>
    public static string Target(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.Port > 0 ? $"{uri.Host}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : uri.Host
            : url;

    private static string ServiceName(string service)
    {
        var at = service.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? service[..at] : service;
    }

    /// <summary>Servers of a service (load balancing), or of its weighted services (one level is enough in practice, three at most).</summary>
    private static IReadOnlyList<string> Targets(Dictionary<string, JsonElement> services, string name, int depth)
    {
        if (depth > 3 || !services.TryGetValue(name, out var service))
            return [];
        if (service.TryGetProperty("loadBalancer", out var balancer) && balancer.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
        {
            return servers.EnumerateArray().Select(s => JsonRead.Str(s, "url") ?? JsonRead.Str(s, "address")).OfType<string>().Select(Target)
                .Distinct(StringComparer.Ordinal).ToList();
        }

        if (service.TryGetProperty("weighted", out var weighted) && weighted.TryGetProperty("services", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            var provider = name.Contains('@', StringComparison.Ordinal) ? name[name.IndexOf('@', StringComparison.Ordinal)..] : "";
            return children.EnumerateArray().Select(c => JsonRead.Str(c, "name")).OfType<string>()
                .SelectMany(c => Targets(services, c.Contains('@', StringComparison.Ordinal) ? c : c + provider, depth + 1))
                .Distinct(StringComparer.Ordinal).ToList();
        }

        return [];
    }

    private static Dictionary<string, JsonElement> Services(string? json)
    {
        var services = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return services;
        using var document = JsonDocument.Parse(json);
        foreach (var service in Items(document.RootElement))
        {
            if (JsonRead.Str(service, "name") is { Length: > 0 } name)
                services[name] = service.Clone();
        }

        return services;
    }

    /// <summary>Elements of an API response: an array (Traefik v2 and v3), or a named object (older versions).</summary>
    private static IEnumerable<JsonElement> Items(JsonElement root) => root.ValueKind switch
    {
        JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object),
        JsonValueKind.Object => root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Value),
        _ => []
    };
}
