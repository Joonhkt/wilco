using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Fake reverse proxies of the Reverse proxy page (demo and tests), in the real format, read-only: a Traefik (File provider, API :8080
///     open without a password, Let's Encrypt) that serves seven sites including four for Terrakube, and an internal HAProxy read over simulated
///     SSH (haproxy.cfg, *.example.com certificate, a 503 refusal by default). A HAProxy whose name contains "recette" refuses the
///     wilco key (configuration unreadable), a host starting with "dead" does not answer, a host containing "ancien" still has the root
///     script of an earlier version (order <c>status</c> unknown), a host containing "arret" has its HAProxy stopped.
/// </summary>
public static partial class FakeReverseProxies
{
    /// <summary>Accepted write account ("Reverse proxy: write account" setting).</summary>
    public const string WriteUser = "wilco";

    public const string TraefikStaticPath = "/etc/traefik/traefik.yml";
    public const string TraefikDirectory = "/etc/traefik/dynamic";

    /// <summary>
    ///     Files of the fake proxies: haproxy.cfg, Traefik's static configuration and its folder of files, written by the
    ///     wilco catalogue commands only (root script of the instance: read, base64 write, removal; HAProxy: haproxy -c and reload inside).
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> _Files = new(StringComparer.Ordinal)
    {
        [HaProxyConfigPath] = HaProxyConfig,
        [TraefikStaticPath] = "entryPoints:\n  web:\n    address: \":80\"\n  websecure:\n    address: \":443\"\nproviders:\n  file:\n    directory: /etc/traefik/dynamic\n    watch: true\n"
    };

    /// <summary>Accounts (host, user) whose key runs any order, as when another line with the same key stays in authorized_keys (tests).</summary>
    public static ConcurrentDictionary<(string Host, string User), bool> FreeKeys { get; } = new();

    /// <summary>Site whose router stays when its file is removed, as when Traefik does not watch its directory (tests).</summary>
    public static string? FrozenSite { get; set; }

    private static readonly ConcurrentDictionary<string, string> _Frozen = new(StringComparer.Ordinal);

    /// <summary>SSH host key fingerprint of the fake HAProxy ("SHA256:…" like SSH.NET).</summary>
    public const string HaProxyHostKey = "SHA256:ZmFrZWhhcHJveHlob3N0a2V5ZXhhbXBsZWxvY2FsMDA";

    /// <summary>Read-only account expected by the fake HAProxy.</summary>
    public const string HaProxyUser = "wilco-ro";

    public const string HaProxyConfigPath = "/etc/haproxy/haproxy.cfg";

    public static void Map(WebApplication app)
    {
        MapTraefik(app.MapGroup("/traefik"));
        MapHaProxy(app.MapGroup("/haproxy"));
    }

    // ============================================================================ Traefik (API v3)

    private static readonly (string Name, string Host, string Url)[] _TraefikSites =
    [
        ("forgejo", "forgejo.example.com", "http://172.21.0.54:3000"),
        ("nextcloud", "nextcloud.example.com", "http://172.21.0.55:80"),
        ("terrakube-ui", "terrakube.example.com", "http://10.0.110.41:3000"),
        ("terrakube-api", "api-terrakube.example.com", "http://10.0.110.41:8080"),
        ("terrakube-dex", "dex-terrakube.example.com", "http://10.0.110.41:5556"),
        ("terrakube-registry", "registry-terrakube.example.com", "http://10.0.110.41:8075"),
        ("uptime-kuma", "uptime.example.net", "http://172.21.0.42:3001")
    ];

    private static void MapTraefik(RouteGroupBuilder traefik)
    {
        traefik.MapGet("/api/http/routers", () =>
        {
            var routers = new JsonArray();
            foreach (var (name, host, _) in _TraefikSites)
            {
                routers.Add(new JsonObject
                {
                    ["entryPoints"] = new JsonArray("websecure"), ["service"] = name, ["rule"] = $"Host(`{host}`)", ["priority"] = host.Length + 7,
                    ["tls"] = new JsonObject { ["certResolver"] = "letsencrypt" }, ["status"] = "enabled", ["using"] = new JsonArray("websecure"),
                    ["name"] = $"{name}@file", ["provider"] = "file"
                });
            }

            // 80 → 443 redirect and dashboard: towards internal services, these are not sites.
            routers.Add(new JsonObject
            {
                ["entryPoints"] = new JsonArray("web"), ["middlewares"] = new JsonArray("redirect-to-https@file"), ["service"] = "noop@internal",
                ["rule"] = "HostRegexp(`.+`)", ["priority"] = 1, ["status"] = "enabled", ["using"] = new JsonArray("web"), ["name"] = "web-to-websecure@file",
                ["provider"] = "file"
            });
            routers.Add(new JsonObject
            {
                ["entryPoints"] = new JsonArray("traefik"), ["service"] = "api@internal", ["rule"] = "PathPrefix(`/api`) || PathPrefix(`/dashboard`)",
                ["priority"] = 9223372036854775806, ["status"] = "enabled", ["using"] = new JsonArray("traefik"), ["name"] = "api@internal", ["provider"] = "internal"
            });
            // Sites written by wilco: one router per "wilco-*.yml" file of the folder, in error if its file contains "BROKEN".
            foreach (var (path, content) in _Files.Concat(FrozenSite is null ? [] : _Frozen.Where(f => !_Files.ContainsKey(f.Key))).Where(f => f.Key.StartsWith(TraefikDirectory + "/wilco-", StringComparison.Ordinal) && f.Key.EndsWith(".yml", StringComparison.Ordinal)))
            {
                var name = path[(TraefikDirectory.Length + 1)..^4];
                // Simulated refusal (tests of the grouped action): a "broken-…" site sent to 203.0.113.0/24 (TEST-NET-3) has its router in error.
                var broken = content.Contains("BROKEN", StringComparison.Ordinal)
                             || (content.Contains("Host(`broken-", StringComparison.Ordinal) && content.Contains("://203.0.113.", StringComparison.Ordinal));
                routers.Add(new JsonObject
                {
                    ["entryPoints"] = new JsonArray(EntryPoint().Match(content).Groups[1].Value), ["service"] = name,
                    ["rule"] = Rule().Match(content).Groups[1].Value, ["status"] = broken ? "disabled" : "enabled", ["name"] = $"{name}@file", ["provider"] = "file",
                    ["middlewares"] = new JsonArray([.. Middlewares().Match(content).Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(m => (JsonNode?)JsonValue.Create(m.TrimStart('-', ' ')))]),
                    ["error"] = broken ? new JsonArray("field not found, node: BROKEN") : null,
                    ["tls"] = content.Contains("tls:", StringComparison.Ordinal) ? new JsonObject { ["certResolver"] = Resolver().Match(content).Groups[1].Value } : null
                });
            }

            return Results.Json(routers);
        });
        traefik.MapGet("/api/entrypoints", () => Results.Json(new JsonArray(
            new JsonObject { ["name"] = "web", ["address"] = ":80" }, new JsonObject { ["name"] = "websecure", ["address"] = ":443" },
            new JsonObject { ["name"] = "traefik", ["address"] = ":8080" })));
        traefik.MapGet("/api/http/middlewares", () => Results.Json(new JsonArray(
            new JsonObject { ["name"] = "redirect-to-https@file", ["provider"] = "file", ["status"] = "enabled" },
            new JsonObject { ["name"] = "secure-headers@file", ["provider"] = "file", ["status"] = "enabled" })));
        traefik.MapGet("/api/http/services", () =>
        {
            var services = new JsonArray();
            foreach (var (path, content) in _Files.Where(f => f.Key.StartsWith(TraefikDirectory + "/wilco-", StringComparison.Ordinal) && f.Key.EndsWith(".yml", StringComparison.Ordinal)))
            {
                var name = path[(TraefikDirectory.Length + 1)..^4];
                var url = Url().Match(content).Groups[1].Value;
                services.Add(new JsonObject
                {
                    ["loadBalancer"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["url"] = url }) }, ["status"] = "enabled",
                    ["name"] = $"{name}@file", ["provider"] = "file", ["type"] = "loadbalancer"
                });
            }

            foreach (var (name, _, url) in _TraefikSites)
            {
                services.Add(new JsonObject
                {
                    ["loadBalancer"] = new JsonObject { ["servers"] = new JsonArray(new JsonObject { ["url"] = url }), ["passHostHeader"] = true },
                    ["status"] = "enabled", ["usedBy"] = new JsonArray($"{name}@file"), ["serverStatus"] = new JsonObject { [url] = "UP" },
                    ["name"] = $"{name}@file", ["provider"] = "file", ["type"] = "loadbalancer"
                });
            }

            services.Add(new JsonObject
            {
                ["status"] = "enabled", ["usedBy"] = new JsonArray("api@internal"), ["name"] = "api@internal", ["provider"] = "internal"
            });
            services.Add(new JsonObject { ["status"] = "enabled", ["name"] = "noop@internal", ["provider"] = "internal" });
            return Results.Json(services);
        });
    }

    // ============================================================================ HAProxy over SSH (simulated, no SSH connection)

    /// <summary>
    ///     Not an API endpoint: wilco's SSH session played in the demo (Wilco:DemoReverseProxy:ShellUrl). Only the wilco-ro and wilco accounts are
    ///     accepted; its key only runs "cat" of haproxy.cfg (command=…,restrict), like the lines the page has you paste.
    /// </summary>
    private static void MapHaProxy(RouteGroupBuilder ssh)
    {
        ssh.MapGet("/ssh/connect", (string? host, string? user) =>
        {
            if (string.IsNullOrWhiteSpace(host) || host.StartsWith("dead", StringComparison.Ordinal))
                return Results.Text("Connection refused", "text/plain", statusCode: 502);
            return host.Contains("recette", StringComparison.Ordinal) || user is not (HaProxyUser or WriteUser)
                ? Results.Text("Permission denied (publickey).", "text/plain", statusCode: 403)
                : Results.Json(new { hostKey = HaProxyHostKey });
        });
        ssh.MapGet("/ssh", (string? host, string? user, string? command) => command == "echo wilco-probe"
            ? FreeKeys.ContainsKey((host ?? "", user ?? "")) ? Results.Json(new { exit = 0, output = "wilco-probe\n" })
            : user == HaProxyUser ? Results.Json(new { exit = 0, output = _Files[HaProxyConfigPath] })
            : Results.Json(new { exit = 13, output = "" })
            : command == $"cat {HaProxyConfigPath}"
            ? Results.Json(new { exit = 0, output = _Files[HaProxyConfigPath] })
            : Run(host ?? "", command ?? "") is { } run
                ? Results.Json(new { exit = run.Exit, output = run.Output })
                : Results.Json(new { exit = 1, output = $"{command?.Replace("cat ", "cat: ", StringComparison.Ordinal)}: Permission denied\n" }));
    }

    [GeneratedRegex(@"^(?:printf '%s' '(?<b64>[A-Za-z0-9+/=]*)' \| base64 -d \| )?(?:sudo -n )?/usr/local/lib/wilco/proxy-[0-9a-f]{12} (?:(?<verb>static)|(?<verb>read|put|rm) (?<site>[a-z0-9][a-z0-9_-]*)|(?<cfg>read|status)|(?<cfg>put) (?<hash>[0-9a-f]{64}) [1-9][0-9]?)$")]
    private static partial Regex HelperCmd();

    [GeneratedRegex("entryPoints:\\n\\s+- (\\S+)")]
    private static partial Regex EntryPoint();

    [GeneratedRegex("rule: \"([^\"]+)\"")]
    private static partial Regex Rule();

    [GeneratedRegex("middlewares:\n((?:\\s+- \\S+\n)+)")]
    private static partial Regex Middlewares();

    [GeneratedRegex("certResolver: (\\S+)")]
    private static partial Regex Resolver();

    [GeneratedRegex("url: \"([^\"]+)\"")]
    private static partial Regex Url();

    /// <summary>
    ///     Commands of the wilco write catalogue (root script of the instance), played on the in-memory files; haproxy -c refuses a
    ///     use_backend towards an absent backend or the word "BROKEN"; null: unknown command (refused).
    /// </summary>
    private static (int Exit, string Output)? Run(string host, string command)
    {
        var helper = HelperCmd().Match(command);
        if (!helper.Success)
            return null;
        if (helper.Groups["cfg"].Value == "status")
            return (host.Contains("ancien", StringComparison.Ordinal) ? 2 : host.Contains("arret", StringComparison.Ordinal) ? 12 : 0, "");
        if (helper.Groups["cfg"].Success)
            return Haproxy(helper.Groups["cfg"].Value, helper.Groups["b64"], helper.Groups["hash"].Value);
        // Root script of the instance (Traefik): static configuration, or file of a wilco site in the folder.
        var verb = helper.Groups["verb"].Value;
        var path = verb == "static" ? TraefikStaticPath : $"{TraefikDirectory}/wilco-site-{helper.Groups["site"].Value}.yml";
        if (verb is "static" or "read")
            return _Files.TryGetValue(path, out var file) ? (0, file) : (3, "");
        if (verb == "rm")
        {
            if (_Files.TryRemove(path, out var gone) && helper.Groups["site"].Value == FrozenSite)
                _Frozen[path] = gone;
        }
        else if (helper.Groups["b64"].Success)
            _Files[path] = Encoding.UTF8.GetString(Convert.FromBase64String(helper.Groups["b64"].Value));
        else
            return (1, "");
        return (0, "");
    }

    /// <summary>
    ///     Root script of the instance (HAProxy): <c>read</c> reads haproxy.cfg; <c>put</c> runs "haproxy -c" on the new version (refusal:
    ///     exit 5, nothing is changed), keeps the old one as .wilco-prev, puts the new one in place and reloads; file changed since
    ///     wilco read it (fingerprint <paramref name="hash" />): exit 10, nothing is changed.
    /// </summary>
    private static (int Exit, string Output) Haproxy(string verb, Group b64, string hash)
    {
        if (!_Files.TryGetValue(HaProxyConfigPath, out var current))
            return (3, "");
        if (verb == "read")
            return (0, current);
        if (!b64.Success)
            return (1, "");
        if (hash != Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(current))))
            return (10, "la configuration a changé entre-temps, relisez");
        var cfg = Encoding.UTF8.GetString(Convert.FromBase64String(b64.Value));
        var backends = cfg.Split('\n').Select(l => l.Trim().Split(' ')).Where(t => t is ["backend", _, ..]).Select(t => t[1]).ToHashSet(StringComparer.Ordinal);
        var missing = cfg.Split('\n').Select(l => l.Trim().Split(' ')).Where(t => t is ["use_backend", _, ..]).Select(t => t[1]).FirstOrDefault(b => !backends.Contains(b));
        if (cfg.Contains("BROKEN", StringComparison.Ordinal) || missing is not null)
            return (5, $"[ALERT] config : unable to find required use_backend: '{missing ?? "BROKEN"}'.\n[ALERT] Fatal errors found in configuration.");
        _Files[HaProxyConfigPath + ".wilco-prev"] = current;
        _Files[HaProxyConfigPath] = cfg;
        return (0, "Configuration file is valid");
    }

    private const string HaProxyConfig = """
                                         global
                                             log /dev/log local0
                                             maxconn 4096
                                             user haproxy
                                             group haproxy
                                             daemon

                                         defaults
                                             mode http
                                             log global
                                             option httplog
                                             timeout connect 5s
                                             timeout client 1m
                                             timeout server 1m
                                             timeout tunnel 1h

                                         frontend http_in
                                             bind *:80
                                             http-request redirect scheme https code 301

                                         frontend https_in
                                             bind *:443 ssl crt /etc/haproxy/certs/wildcard.example.com.pem
                                             http-request set-header X-Forwarded-Proto https
                                             acl host_grafana hdr(host) -i grafana.example.com
                                             acl host_wiki hdr(host) -i wiki.example.com docs.example.com
                                             acl host_pbs hdr(host) -i pbs.example.com
                                             acl host_semaphore hdr(host) -i semaphore.example.com
                                             acl host_vault hdr(host) -i vault.example.com
                                             use_backend bk_grafana if host_grafana
                                             use_backend bk_bookstack if host_wiki
                                             use_backend bk_pbs if host_pbs
                                             use_backend bk_semaphore if host_semaphore
                                             use_backend bk_vaultwarden if host_vault
                                             # Unknown name: refused (503), nothing is served by default.
                                             default_backend bk_refus

                                         backend bk_grafana
                                             server grafana1 10.0.100.61:3000 check

                                         backend bk_bookstack
                                             server wiki1 10.0.100.62:80 check

                                         backend bk_pbs
                                             server pbs1 10.0.100.20:8007 ssl verify none check

                                         backend bk_semaphore
                                             server semaphore1 10.0.100.63:3000 check

                                         backend bk_vaultwarden
                                             server vaultwarden1 10.0.100.64:8080 check

                                         backend bk_refus
                                             http-request deny deny_status 503

                                         """;
}
