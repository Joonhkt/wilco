using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>Reading of the Traefik API for writing a site: what the window offers, and the state of the written router.</summary>
public static partial class ReverseProxyEditRules
{
    /// <summary>
    ///     Entry points (GET /api/entrypoints, the 443 one first, without "traefik"), resolvers seen on the routers (tls.certResolver),
    ///     middlewares (GET /api/http/middlewares, enabled, without the internal ones).
    /// </summary>
    public static (IReadOnlyList<string> EntryPoints, IReadOnlyList<string> Resolvers, IReadOnlyList<string> Middlewares) TraefikOptions(
        string? routersJson, string? entryPointsJson, string? middlewaresJson)
    {
        var entryPoints = Items(entryPointsJson)
            .Select(e => (Name: JsonRead.Str(e, "name") ?? "", Address: JsonRead.Str(e, "address") ?? ""))
            .Where(e => e.Name.Length > 0 && e.Name != "traefik" && Validation.ReverseProxySiteValidator.IsName(e.Name))
            .OrderBy(e => e.Address.EndsWith(":443", StringComparison.Ordinal) ? 0 : 1).ThenBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => e.Name).ToList();
        var resolvers = Items(routersJson)
            .Select(r => r.TryGetProperty("tls", out var tls) && tls.ValueKind == JsonValueKind.Object ? JsonRead.Str(tls, "certResolver") : null)
            .OfType<string>().Where(Validation.ReverseProxySiteValidator.IsName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var middlewares = Items(middlewaresJson)
            .Where(m => JsonRead.Str(m, "status") != "disabled" && JsonRead.Str(m, "provider") != "internal")
            .Select(m => JsonRead.Str(m, "name")).OfType<string>().Where(Validation.ReverseProxySiteValidator.IsName)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return (entryPoints, resolvers, middlewares);
    }

    /// <summary>
    ///     State of the "wilco-&lt;site&gt;@file" router in GET /api/http/routers: absent, taken, or in error (its errors). With
    ///     <paramref name="written" /> (the site as written), a router that does not yet have this rule, entry points, resolver and middlewares
    ///     is the old one (Traefik reads the directory again after a delay): counted absent, its state says nothing about the new file.
    /// </summary>
    public static (bool Found, string? Error) TraefikRouter(string? routersJson, string site, ReverseProxySiteRequest? written = null, string? servicesJson = null)
    {
        var name = $"{ServicePrefix}{site}@file";
        foreach (var router in Items(routersJson))
        {
            if (JsonRead.Str(router, "name") != name)
                continue;
            // Only the target or certificate changed: the previous router is identical; the service (with <paramref name="servicesJson" />) says whether
            // Traefik has read the file again (without reread, "watch" off, the old router was counted as taken and nothing was put back).
            if (written is not null && (!IsWritten(router, written) || (servicesJson is not null && !ServesTarget(servicesJson, site, written))))
                return (false, null);
            var errors = router.TryGetProperty("error", out var list) && list.ValueKind == JsonValueKind.Array
                ? string.Join(" · ", list.EnumerateArray().Select(e => e.GetString()).OfType<string>())
                : "";
            return JsonRead.Str(router, "status") == "enabled" && errors.Length == 0 ? (true, null) : (true, errors.Length > 0 ? errors : "disabled");
        }

        return (false, null);
    }

    /// <summary>Site removed: is its router gone from GET /api/http/routers? An answer that is not the list of the routers proves nothing: no.</summary>
    public static bool TraefikGone(string? routersJson, string site)
    {
        try
        {
            using var document = JsonDocument.Parse(routersJson ?? "");
            return document.RootElement.ValueKind == JsonValueKind.Array && !TraefikRouter(routersJson, site).Found;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Does the router read carry what wilco has just written? Middlewares compared without their provider ("auth" = "auth@file").</summary>
    private static bool IsWritten(JsonElement router, ReverseProxySiteRequest written)
    {
        static IEnumerable<string> Names(JsonElement e, string key) =>
            e.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(i => i.GetString() ?? "") : [];
        var rule = string.Join(" || ", Validation.ReverseProxySiteValidator.Hosts(written.Hosts).Select(h => $"Host(`{h}`)"));
        var hasTls = router.TryGetProperty("tls", out var tls) && tls.ValueKind == JsonValueKind.Object;
        var resolver = hasTls ? JsonRead.Str(tls, "certResolver") : null;
        return JsonRead.Str(router, "rule") == rule && hasTls == (written.Tls != ReverseProxySiteTls.None) && Names(router, "entryPoints").SequenceEqual([written.EntryPoint ?? ""], StringComparer.Ordinal)
                                                    && (resolver ?? "") == (written.Tls == ReverseProxySiteTls.Resolver ? written.CertResolver ?? "" : "")
                                                    && Names(router, "middlewares").Select(m => m.Split('@')[0])
                                                        .SequenceEqual(written.Middlewares.Select(m => m.Split('@')[0]), StringComparer.Ordinal);
    }

    /// <summary>Does the "wilco-site-&lt;site&gt;@file" service (GET /api/http/services) send to the only written target?</summary>
    private static bool ServesTarget(string servicesJson, string site, ReverseProxySiteRequest written)
    {
        var url = $"{(written.TargetHttps ? "https" : "http")}://{written.Target.Trim()}";
        var service = Items(servicesJson).FirstOrDefault(s => JsonRead.Str(s, "name") == $"{ServicePrefix}{site}@file");
        return service.ValueKind == JsonValueKind.Object && service.TryGetProperty("loadBalancer", out var balancer) && balancer.ValueKind == JsonValueKind.Object
               && balancer.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array
               && servers.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.Object ? JsonRead.Str(s, "url") : null).SequenceEqual([url]);
    }

    private static IEnumerable<JsonElement> Items(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        // Truncated answer or HTML page (authentication portal): nothing read; an exception in the middle of polling left the file written
        // without rollback or audit.
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind switch
            {
                JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToList(),
                JsonValueKind.Object => root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Value.Clone()).ToList(),
                _ => []
            };
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
