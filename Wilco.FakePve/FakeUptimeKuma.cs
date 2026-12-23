using System.Globalization;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Fake Uptime Kuma: a public "clients" status page with one group per client of the fake Metz cluster (company name) and two probes
///     each ("acme · app" over HTTP, "acme · MariaDB" on the database port). Deliberate differences: Citadelle's application is down,
///     Éole's database is in maintenance. Heartbeats, one per minute, end at the moment of reading. The fake Semaphore adds the probes of
///     a client it deploys and removes those of a client it destroys (Proxmox target set).
/// </summary>
/// <param name="registry">Clients of the fake Metz cluster at startup.</param>
public sealed class FakeUptimeKumaState(FakeMetzRegistry registry)
{
    /// <summary>Id of the clients' status page (address "/status/clients").</summary>
    public const string Slug = "clients";

    private const int Beats = 30;

    private readonly Lock _Lock = new();
    private readonly List<FakeKumaMonitor> _Monitors = Seed(registry.Clients);

    /// <summary>Probes of the status page, at this moment.</summary>
    internal IReadOnlyList<FakeKumaMonitor> Monitors
    {
        get
        {
            lock (_Lock)
                return [.. _Monitors];
        }
    }

    /// <summary>Deployed client: a group under its company name, its application (HTTP) and MariaDB (port) probes, up; previous ones are replaced.</summary>
    internal void AddClient(FakeMetzClients.Client client)
    {
        lock (_Lock)
        {
            _Monitors.RemoveAll(m => IsOf(m, client));
            var id = _Monitors.Count == 0 ? 1 : _Monitors.Max(m => m.Id) + 1;
            _Monitors.Add(new FakeKumaMonitor(id, $"{client.Code} · app", client.Name, "http", FakeKumaState.Up, 1)
            {
                Code = client.Code, CertDays = 89
            });
            _Monitors.Add(new FakeKumaMonitor(id + 1, $"{client.Code} · MariaDB", client.Name, "port", FakeKumaState.Up, 1) { Code = client.Code });
        }
    }

    /// <summary>Destroyed client: its probes and its group (its company name) disappear from the status page; number of probes removed.</summary>
    internal int RemoveClient(string code, string? name)
    {
        lock (_Lock)
            return _Monitors.RemoveAll(m => IsOf(m, code, name));
    }

    private static bool IsOf(FakeKumaMonitor monitor, FakeMetzClients.Client client) => IsOf(monitor, client.Code, client.Name);

    private static bool IsOf(FakeKumaMonitor monitor, string code, string? name) =>
        (name is not null && monitor.Group == name) || monitor.Name.StartsWith(code + " · ", StringComparison.Ordinal);

    /// <summary>GET /api/status-page/{slug}: configuration, groups and probes (without URL: "sendUrl" at 0).</summary>
    internal JsonObject? StatusPage(string slug) => slug != Slug
        ? null
        : new JsonObject
        {
            ["config"] = new JsonObject
            {
                ["slug"] = Slug, ["title"] = "Clients", ["description"] = "Disponibilité des serveurs d'application et des bases des clients",
                ["icon"] = "/icon.svg", ["theme"] = "auto", ["published"] = true, ["showTags"] = true, ["domainNameList"] = new JsonArray(),
                ["customCSS"] = "", ["footerText"] = null, ["showPoweredBy"] = true, ["googleAnalyticsId"] = null, ["showCertificateExpiry"] = true,
                ["autoRefreshInterval"] = 300
            },
            ["incident"] = null,
            ["publicGroupList"] = new JsonArray([.. Monitors.GroupBy(m => m.Group).Select((group, index) => (JsonNode)new JsonObject
            {
                ["id"] = index + 1, ["name"] = group.Key, ["weight"] = index + 1,
                ["monitorList"] = new JsonArray([.. group.Select(MonitorJson)])
            })]),
            ["maintenanceList"] = new JsonArray()
        };

    /// <summary>
    ///     GET /api/status-page/heartbeat/{slug}: the last heartbeats of each probe (oldest to newest, UTC time in the format of Uptime
    ///     Kuma's database) and the availability over 24 h ("{id}_24").
    /// </summary>
    internal JsonObject? Heartbeats(string slug)
    {
        if (slug != Slug)
            return null;
        var now = DateTimeOffset.UtcNow;
        var last = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddSeconds(now.Second >= 30 ? 30 : 0);
        var list = new JsonObject();
        var uptime = new JsonObject();
        foreach (var monitor in Monitors)
        {
            list[monitor.Id.ToString(CultureInfo.InvariantCulture)] = new JsonArray([.. Enumerable.Range(0, Beats).Select(i =>
            {
                var age = Beats - 1 - i;
                var (status, message, ping) = monitor.Beat(age);
                return (JsonNode)new JsonObject
                {
                    ["status"] = status, ["time"] = last.AddMinutes(-age).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                    ["msg"] = message, ["ping"] = ping
                };
            })]);
            uptime[$"{monitor.Id}_24"] = monitor.Uptime24h;
        }

        return new JsonObject { ["heartbeatList"] = list, ["uptimeList"] = uptime };
    }

    /// <summary>
    ///     Probe in the status page format: "client" tag ("Show Tags") and, for an HTTPS probe, certificate expiry ("Show Certificate
    ///     Expiry"), like Uptime Kuma 1.23 and later; the address is not published (sendUrl 0).
    /// </summary>
    private static JsonNode MonitorJson(FakeKumaMonitor m)
    {
        var json = new JsonObject
        {
            ["id"] = m.Id, ["name"] = m.Name, ["sendUrl"] = 0, ["type"] = m.Type,
            ["tags"] = m.Code is null
                ? new JsonArray()
                : new JsonArray(new JsonObject { ["id"] = 1, ["monitor_id"] = m.Id, ["tag_id"] = 1, ["value"] = m.Code, ["name"] = "client", ["color"] = "#059669" })
        };
        if (m.CertDays is { } days)
        {
            json["certExpiryDaysRemaining"] = days;
            json["validCert"] = true;
        }

        return json;
    }

    /// <summary>
    ///     GET /api/badge/{id}/uptime/{heures}: badge-maker SVG badge, accessible label "Uptime (30d): 99.98%"; unknown probe → "N/A" badge,
    ///     like Uptime Kuma.
    /// </summary>
    internal string UptimeBadge(int id, int hours)
    {
        var monitor = Monitors.FirstOrDefault(m => m.Id == id);
        var label = hours % 24 == 0 ? $"Uptime ({(hours / 24).ToString(CultureInfo.InvariantCulture)}d)" : $"Uptime ({hours.ToString(CultureInfo.InvariantCulture)}h)";
        var value = monitor is null ? "N/A" : (monitor.Uptime30d * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        var color = monitor is null ? "#9f9f9f" : monitor.Uptime30d >= 0.99 ? "#4c1" : "#e05d44";
        return "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"132\" height=\"20\" role=\"img\" " +
               $"aria-label=\"{label}: {value}\"><title>{label}: {value}</title><g shape-rendering=\"crispEdges\"><rect width=\"83\" height=\"20\" " +
               $"fill=\"#555\"/><rect x=\"83\" width=\"49\" height=\"20\" fill=\"{color}\"/></g><g fill=\"#fff\" text-anchor=\"middle\" " +
               "font-family=\"Verdana,Geneva,DejaVu Sans,sans-serif\" text-rendering=\"geometricPrecision\" font-size=\"110\">" +
               $"<text x=\"425\" y=\"140\" transform=\"scale(.1)\" fill=\"#fff\" textLength=\"730\">{label}</text><text x=\"1065\" y=\"140\" " +
               $"transform=\"scale(.1)\" fill=\"#fff\" textLength=\"390\">{value}</text></g></svg>";
    }

    // Deliberate differences (client management): ACME's certificate at 23 days (orange), Citadelle's at 5 days (red); ACME's application
    // down for three minutes about twenty minutes ago ("last outage").
    private static readonly Dictionary<string, int> _CertDays = new(StringComparer.Ordinal)
    {
        ["acme"] = 23, ["boreal"] = 71, ["citadel"] = 5, ["delta"] = 58, ["eole"] = 112, ["fjord"] = 34
    };

    private static List<FakeKumaMonitor> Seed(IEnumerable<FakeMetzClients.Client> clients)
    {
        var monitors = new List<FakeKumaMonitor>();
        foreach (var client in clients)
        {
            var down = client.Code == "citadel";
            var maintenance = client.Code == "eole";
            monitors.Add(new FakeKumaMonitor(2 * client.Index + 1, $"{client.Code} · app", client.Name, "http", down ? FakeKumaState.Down : FakeKumaState.Up,
                down ? 0.9653 : 0.9996 - client.Index * 0.0002)
            {
                Code = client.Code, CertDays = _CertDays.TryGetValue(client.Code, out var days) ? days : 60, Uptime30d = down ? 0.9871 : 0.9993 - client.Index * 0.0003,
                PastOutage = client.Code == "acme" ? 18 : null
            });
            monitors.Add(new FakeKumaMonitor(2 * client.Index + 2, $"{client.Code} · MariaDB", client.Name, "port",
                maintenance ? FakeKumaState.Maintenance : FakeKumaState.Up, 1) { Code = client.Code, Uptime30d = maintenance ? 0.9958 : 1 });
        }

        return monitors;
    }
}

internal enum FakeKumaState
{
    Up,
    Down,
    Maintenance
}

/// <summary>Probe: down or in maintenance since its last heartbeats, up before.</summary>
internal sealed record FakeKumaMonitor(int Id, string Name, string Group, string Type, FakeKumaState State, double Uptime24h)
{
    /// <summary>Client code ("client" tag of the probe).</summary>
    public string? Code { get; init; }

    /// <summary>Days before the certificate expires (HTTPS probe), null for a probe without a certificate.</summary>
    public int? CertDays { get; init; }

    /// <summary>Availability over 30 days (badge).</summary>
    public double Uptime30d { get; init; } = 1;

    /// <summary>Past outage of three heartbeats, started this many minutes ago (null: none).</summary>
    public int? PastOutage { get; init; }

    /// <summary>Heartbeat from <paramref name="age" /> minutes ago: status (0 to 3), message, response time.</summary>
    public (int Status, string Message, int? Ping) Beat(int age) => State switch
    {
        FakeKumaState.Down when age < 6 => (0, "timeout of 48000ms exceeded", null),
        _ when PastOutage is { } outage && age <= outage && age > outage - 3 => (0, "connect ECONNREFUSED 172.17.0.11:443", null),
        FakeKumaState.Maintenance when age < 12 => (3, "", null),
        _ => (1, Type == "http" ? "200 - OK" : "", Type == "http" ? 38 + (Id * 7 + age * 3) % 45 : 1 + (Id + age) % 4)
    };
}

/// <summary>/kuma routes of the fake Uptime Kuma: public status pages, without authentication; unknown page → 404 "fail".</summary>
internal static class FakeUptimeKumaApi
{
    public static void Map(RouteGroupBuilder kuma, FakeUptimeKumaState state)
    {
        // Dashboard home page, public (read by the interface): the "Address" step of the wizard checks there that Uptime Kuma answers.
        kuma.MapGet("/api/entry-page", () => Results.Text(new JsonObject { ["type"] = "entryPage", ["entryPage"] = "dashboard" }.ToJsonString(FakeJson.Options),
            "application/json"));
        kuma.MapGet("/api/status-page/{slug}", (string slug) => Found(state.StatusPage(slug)));
        // Public status page ("Uptime Kuma" link of the client page, opened by the browser): the list of probes.
        kuma.MapGet("/status/{slug}", (string slug) => state.StatusPage(slug) is { } page
            ? Results.Content(FakeWebPage.List("Uptime Kuma", $"Page de statut « {slug} »",
                (page["publicGroupList"]?.AsArray() ?? []).SelectMany(g => g?["monitorList"]?.AsArray() ?? []).Select(m => m?["name"]?.GetValue<string>() ?? "?")),
                "text/html; charset=utf-8")
            : Results.NotFound());
        kuma.MapGet("/api/status-page/heartbeat/{slug}", (string slug) => Found(state.Heartbeats(slug)));
        kuma.MapGet("/api/badge/{id:int}/uptime/{hours:int}", (int id, int hours) => Results.Text(state.UptimeBadge(id, hours), "image/svg+xml"));
    }

    private static IResult Found(JsonObject? json) =>
        json is null
            ? Results.Text(new JsonObject { ["status"] = "fail", ["msg"] = "Status Page Not Found" }.ToJsonString(FakeJson.Options), "application/json",
                statusCode: StatusCodes.Status404NotFound)
            : Results.Text(json.ToJsonString(FakeJson.Options), "application/json");
}
