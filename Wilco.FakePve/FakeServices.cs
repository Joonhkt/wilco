using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Settings of the fake services (FAKEPVE_MODE=services, FAKEPVE_ODOO_*, FAKEPVE_SMTP_*, FAKEPVE_SEMAPHORE_* and
///     FAKEPVE_GUACAMOLE_* variables).
/// </summary>
public sealed record FakeServicesOptions
{
    /// <summary>Database, login and API key expected by the fake Odoo (common.login).</summary>
    public string OdooDatabase { get; init; } = "example";

    public string OdooLogin { get; init; } = "wilco@example.com";
    public string OdooKey { get; init; } = "demo-odoo-key";

    /// <summary>Port of the fake SMTP server: 0 = a free port (tests), negative = no SMTP server.</summary>
    public int SmtpPort { get; init; } = 2525;

    /// <summary>SMTP listening address: all interfaces (container) or loopback (tests).</summary>
    public string SmtpBindAddress { get; init; } = "0.0.0.0";

    /// <summary>Required SMTP account; empty: any authentication is accepted, and sending without authentication too.</summary>
    public string? SmtpUser { get; init; }

    public string? SmtpPassword { get; init; }

    /// <summary>API token expected by the fake Semaphore ("Authorization: Bearer …").</summary>
    public string SemaphoreToken { get; init; } = "demo-semaphore-token";

    /// <summary>Token expected by the fake Terrakube ("Authorization: Bearer …").</summary>
    public string TerrakubeToken { get; init; } = "demo-terrakube-token";

    /// <summary>Duration of a step of the fake Semaphore's simulated tasks (one log line): short in tests.</summary>
    public TimeSpan SemaphoreStep { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <summary>
    ///     Proxmox target of the fake Semaphore (FAKEPVE_SEMAPHORE_PVE_URL, the fake Metz Proxmox: "http://pve-metz.example.com:8006"):
    ///     "Deploy a client" creates the pool and the VMs there, "Destroy an environment" removes them, through the real API of the fake
    ///     Proxmox. Null: deployment and destruction only write their log.
    /// </summary>
    public string? SemaphorePveUrl { get; init; }

    /// <summary>Proxmox API token of the fake Semaphore (FAKEPVE_SEMAPHORE_PVE_TOKEN), the one the fake Metz Proxmox expects.</summary>
    public string SemaphorePveTokenId { get; init; } = "wilco@pve!wilco";

    /// <summary>Secret of this token (FAKEPVE_SEMAPHORE_PVE_SECRET).</summary>
    public string SemaphorePveTokenSecret { get; init; } = "00000000-0000-0000-0000-000000000000";

    /// <summary>The fake Semaphore acts on a fake Proxmox (target set).</summary>
    public bool SemaphoreProvisions => !string.IsNullOrWhiteSpace(SemaphorePveUrl);

    /// <summary>Service account and password expected by the fake Guacamole (POST /api/tokens).</summary>
    public string GuacamoleUser { get; init; } = "wilco";

    public string GuacamolePassword { get; init; } = "demo-guacamole";

    /// <summary>Inactivity beyond which the fake Guacamole refuses a token (60 min, like Guacamole).</summary>
    public TimeSpan GuacamoleTokenIdle { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>Fake firewalls and fake UniFi controller (Network report).</summary>
    public FakeNetworkOptions Network { get; init; } = new();

    /// <summary>Fake management cards (iDRAC, iLO): expected account, task duration.</summary>
    public FakeRedfishOptions Redfish { get; init; } = new();

    /// <summary>Fake OpenID provider (/oidc): expected client, issuer, signing key.</summary>
    public FakeOpenIdOptions OpenId { get; init; } = new();

    /// <summary>Fake IPMI cards (old servers without Redfish): UDP port, expected password.</summary>
    public FakeIpmiOptions Ipmi { get; init; } = new();

    public static bool IsServicesMode(string? mode) => string.Equals(mode, "services", StringComparison.OrdinalIgnoreCase);

    public static FakeServicesOptions FromEnvironment() => new()
    {
        OdooDatabase = Env("FAKEPVE_ODOO_DB") ?? "example",
        OdooLogin = Env("FAKEPVE_ODOO_LOGIN") ?? "wilco@example.com",
        OdooKey = Env("FAKEPVE_ODOO_KEY") ?? "demo-odoo-key",
        SmtpPort = int.TryParse(Env("FAKEPVE_SMTP_PORT"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : 2525,
        SmtpUser = Env("FAKEPVE_SMTP_USER"),
        SmtpPassword = Env("FAKEPVE_SMTP_PASSWORD"),
        SemaphoreToken = Env("FAKEPVE_SEMAPHORE_TOKEN") ?? "demo-semaphore-token",
        TerrakubeToken = Env("FAKEPVE_TERRAKUBE_TOKEN") ?? "demo-terrakube-token",
        SemaphoreStep = TimeSpan.FromMilliseconds(int.TryParse(Env("FAKEPVE_SEMAPHORE_STEP_MS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step)
            ? Math.Clamp(step, 10, 60_000)
            : 700),
        SemaphorePveUrl = Env("FAKEPVE_SEMAPHORE_PVE_URL"),
        SemaphorePveTokenId = Env("FAKEPVE_SEMAPHORE_PVE_TOKEN") ?? "wilco@pve!wilco",
        SemaphorePveTokenSecret = Env("FAKEPVE_SEMAPHORE_PVE_SECRET") ?? "00000000-0000-0000-0000-000000000000",
        GuacamoleUser = Env("FAKEPVE_GUACAMOLE_USER") ?? "wilco",
        GuacamolePassword = Env("FAKEPVE_GUACAMOLE_PASSWORD") ?? "demo-guacamole",
        Network = FakeNetworkOptions.FromEnvironment(),
        Redfish = FakeRedfishOptions.FromEnvironment(),
        OpenId = FakeOpenIdOptions.FromEnvironment(),
        Ipmi = FakeIpmiOptions.FromEnvironment()
    };

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

/// <summary>Ticket created in the fake Odoo: values received as is.</summary>
public sealed record FakeOdooTicket(long Id, DateTimeOffset CreatedAt, string Model, IReadOnlyDictionary<string, JsonElement> Values)
{
    public string? Name => Text("name");
    public string? Description => Text("description");
    public long? TeamId => Values.TryGetValue("team_id", out var team) && team.TryGetInt64(out var id) ? id : null;

    public string? Text(string field) => Values.TryGetValue(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Message received by the fake Teams webhook: card title and text, raw payload.</summary>
public sealed record FakeTeamsMessage(DateTimeOffset ReceivedAt, string Title, string Text, string Raw);

/// <summary>Call received by the fake outgoing webhook: path, event, signature, raw payload, status returned.</summary>
public sealed record FakeWebhookCall(DateTimeOffset ReceivedAt, string Path, string? Event, string? Signature, string? ContentType, string Raw, int Status,
    string? SignatureV1 = null, string? Timestamp = null);

/// <summary>Mail received by the demo mailbox: envelope, decoded subject and text, raw message.</summary>
public sealed record FakeMail(long Id, DateTimeOffset ReceivedAt, string From, IReadOnlyList<string> To, string Subject, string? Text, string Raw);

/// <summary>In-memory state of the fake services (the last 500 items of each kind).</summary>
public sealed class FakeServicesState
{
    private const int Keep = 500;

    private readonly Lock _Lock = new();
    private readonly List<FakeOdooTicket> _Tickets = [];
    private readonly List<FakeTeamsMessage> _Teams = [];
    private readonly List<FakeWebhookCall> _Webhooks = [];
    private readonly List<FakeMail> _Mails = [];
    // Continuation of tickets no. 1017 to 1020 of the demo's notification log.
    private long _NextTicket = 1021;
    private long _NextMail = 1;

    public IReadOnlyList<FakeOdooTicket> Tickets
    {
        get
        {
            lock (_Lock)
                return [.. _Tickets];
        }
    }

    public IReadOnlyList<FakeTeamsMessage> TeamsMessages
    {
        get
        {
            lock (_Lock)
                return [.. _Teams];
        }
    }

    public IReadOnlyList<FakeWebhookCall> WebhookCalls
    {
        get
        {
            lock (_Lock)
                return [.. _Webhooks];
        }
    }

    public IReadOnlyList<FakeMail> Mails
    {
        get
        {
            lock (_Lock)
                return [.. _Mails];
        }
    }

    internal long AddTicket(string model, IReadOnlyDictionary<string, JsonElement> values)
    {
        lock (_Lock)
        {
            var id = _NextTicket++;
            Add(_Tickets, new FakeOdooTicket(id, DateTimeOffset.UtcNow, model, values));
            return id;
        }
    }

    internal void AddTeamsMessage(FakeTeamsMessage message)
    {
        lock (_Lock)
            Add(_Teams, message);
    }

    internal void AddWebhookCall(FakeWebhookCall call)
    {
        lock (_Lock)
            Add(_Webhooks, call);
    }

    internal long AddMail(string from, IReadOnlyList<string> to, string raw)
    {
        var (subject, text) = ("", (string?)null);
        try
        {
            (subject, text) = FakeMailParser.Parse(raw);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            // Unreadable message (unknown character set…): kept raw.
        }

        lock (_Lock)
        {
            var id = _NextMail++;
            Add(_Mails, new FakeMail(id, DateTimeOffset.UtcNow, from, to, subject, text, raw));
            return id;
        }
    }

    private static void Add<T>(List<T> list, T item)
    {
        list.Add(item);
        if (list.Count > Keep)
            list.RemoveAt(0);
    }
}

/// <summary>
///     Fake services of the demo and the tests (FAKEPVE_MODE=services, port 8090 by default), one path prefix per service:
///     <c>/odoo</c> (Odoo's JSON-RPC), <c>/teams</c> ("Workflows" webhook), <c>/mail</c> (mailbox of the fake SMTP server), <c>/semaphore</c>
///     (Semaphore REST API), <c>/guacamole</c> (Guacamole REST API and client page), <c>/kuma</c> (Uptime Kuma status pages).
/// </summary>
public static class FakeServicesApp
{
    private const string Index = """
                                 Faux services de démonstration de wilco (jamais en production)
                                   POST /odoo/jsonrpc    JSON-RPC d'Odoo (common.version, common.login, object.execute_kw : create, fields_get)
                                   GET  /odoo/tickets    tickets créés
                                   POST /teams/webhook   webhook « Workflows » de Teams (carte adaptative)
                                   GET  /teams/messages  messages reçus
                                   POST /webhook/{nom}   webhook sortant générique (JSON, Slack, Mattermost, GitLab) : 200 ; « fail… » : 500, « refuse… » : 400
                                   GET  /webhook/messages appels reçus (en-têtes X-Wilco-Event et X-Wilco-Signature compris)
                                   GET  /mail/messages   mails reçus par le faux serveur SMTP
                                   *    /semaphore/api/… Semaphore v2.10 API (Bearer token): projects, templates, environments, tasks
                                   *    /guacamole/api/… Guacamole 1.5 API: tokens, connections and groups, lab writes; GET /guacamole/: client page
                                   GET  /kuma/api/entry-page                     page d'accueil (publique) d'Uptime Kuma
                                   GET  /kuma/api/status-page/clients            page de statut d'Uptime Kuma
                                   GET  /kuma/api/status-page/heartbeat/clients  battements de ses sondes
                                   GET  /pfsense/api/v2/…  API REST pfSense (clé X-API-Key) : phases IPsec, SA
                                   *    /stormshield/…     API Stormshield : /auth/admin.html, /api/auth/login, /api/command (MONITOR GETSPD, GETSA)
                                   GET  /strongswan/ssh?…  strongSwan en SSH joué (swanctl, ipsec statusall)
                                   GET  /unifi/proxy/network/… contrôleur UniFi (clé X-API-KEY) : équipements, clients, réseaux, VPN site à site
                                   GET  /traefik/api/http/…  API de Traefik v3 (ouverte) : routeurs et services
                                   GET  /haproxy/ssh?…     HAProxy en SSH joué (cat de haproxy.cfg, compte wilco-ro)
                                   *    /{carte}/redfish/v1/… Redfish management cards (Basic): Systems (Reset), UpdateService (SimpleUpdate), TaskService
                                   GET  /oidc/.well-known/openid-configuration  fournisseur OpenID « SSO Example » : choix d'un compte de démo, code (PKCE), jetons signés, groupes
                                   UDP 6623                cartes IPMI 2.0 (RMCP+, suite 3), une par compte : Get Chassis Status, Chassis Control
                                   POST /osv/v1/querybatch    faux OSV : failles des paquets des VM simulées
                                   GET  /osv/v1/vulns/{id}    fiche d'une faille ; GET /osv/fail?on=1 : la base ne répond plus
                                   GET  /endoflife/api/{p}.json faux endoflife.date : branches d'un produit
                                   GET  /kev/known_exploited_vulnerabilities.json faux KEV (CISA) ; GET /kev/fail?on=1 : la base ne répond plus
                                   GET  /epss?cve=…        faux EPSS (FIRST) ; GET /epss/fail?on=1 : la base ne répond plus
                                   GET  /debian-tracker/data/json faux traqueur Debian ; GET /debian-tracker/fix?on=1 : correctif paru pour CVE-2025-53859 (nginx) ; /debian-tracker/fail?on=1 : injoignable
                                 """;

    public static WebApplication Build(FakeServicesOptions options, string[]? args = null, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args ?? []);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<FakeServicesState>();
        builder.Services.AddSingleton<FakeMetzRegistry>();
        // Deployment and destruction of clients on the fake Metz Proxmox (target set); the tests plug the in-memory fake Proxmox in there.
        builder.Services.AddHttpClient(FakeMetzProvisioner.HttpClientName);
        builder.Services.AddHostedService<FakeMetzProvisioner>();
        builder.Services.AddSingleton<FakeSemaphoreState>();
        builder.Services.AddSingleton<FakeTerrakubeState>();
        builder.Services.AddSingleton<FakePackagesState>();
        builder.Services.AddSingleton<FakeGuacamoleState>();
        builder.Services.AddSingleton<FakeUptimeKumaState>();
        builder.Services.AddSingleton<FakeRedfishState>();
        builder.Services.AddSingleton<FakeIpmiState>();
        builder.Services.AddSingleton<FakeIpmiServer>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<FakeIpmiServer>());
        builder.Services.AddSingleton<FakeSmtpServer>();
        builder.Services.AddSingleton(new FakeOpenId(options.OpenId));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<FakeSmtpServer>());
        configure?.Invoke(builder);

        var app = builder.Build();
        var state = app.Services.GetRequiredService<FakeServicesState>();
        app.MapGet("/", () => Results.Text(Index, "text/plain; charset=utf-8"));
        FakeOdooApi.Map(app.MapGroup("/odoo"), state, options);
        FakeTeamsApi.Map(app.MapGroup("/teams"), state);
        FakeWebhookApi.Map(app.MapGroup("/webhook"), state);
        app.MapGet("/mail/messages", () => Results.Json(state.Mails.Reverse()));
        FakeSemaphoreApi.Map(app.MapGroup("/semaphore"), app.Services.GetRequiredService<FakeSemaphoreState>(), options);
        FakeGuacamoleApi.Map(app.MapGroup("/guacamole"), app.Services.GetRequiredService<FakeGuacamoleState>(), options);
        FakeUptimeKumaApi.Map(app.MapGroup("/kuma"), app.Services.GetRequiredService<FakeUptimeKumaState>());
        FakeGatusApi.Map(app.MapGroup("/gatus"));
        FakeTerrakubeApi.Map(app.MapGroup("/terrakube"), options.TerrakubeToken, app.Services.GetRequiredService<FakeTerrakubeState>());
        FakePackagesApi.Map(app.MapGroup("/paquets"), app.Services.GetRequiredService<FakePackagesState>());
        // Network report: fake pfSense (/pfsense), Stormshield (/stormshield), strongSwan over played SSH (/strongswan) and UniFi controller
        // (/unifi).
        FakeNetworkAppliances.Map(app, options.Network);
        // Reverse proxy page: fake Traefik (/traefik) and fake HAProxy over played SSH (/haproxy).
        FakeReverseProxies.Map(app);
        // Host hardware: fake Redfish management cards (iDRAC, iLO), per host (/redfish/v1) or per prefix (/{carte}/redfish/v1).
        FakeRedfishApi.Map(app, app.Services.GetRequiredService<FakeRedfishState>(), options.Redfish);
        // Login of the demo "with a login page": fake OpenID provider (/oidc), same people as the fake directory.
        FakeOpenId.Map(app.MapGroup("/oidc"), app.Services.GetRequiredService<FakeOpenId>());
        // Versions and vulnerabilities: fake OSV (/osv) and fake endoflife.date (/endoflife).
        FakeVulnerabilityApi.Map(app);
        // Failles Windows : faux MSRC (/msrc).
        FakeMsrcApi.Map(app);
        // "Real risk" sort: fake CISA KEV (/kev) and fake FIRST EPSS (/epss).
        FakeExploitApi.Map(app);
        // Vulnerabilities without a published fix: fake Debian security tracker (/debian-tracker).
        FakeDebianTrackerApi.Map(app);
        return app;
    }
}

/// <summary>
///     Fake Odoo: JSON-RPC (POST /odoo/jsonrpc) in the real format, errors included ("Odoo Server Error" and exception details),
///     helpdesk.ticket with two teams (1: Support IT, 2: Infrastructure).
/// </summary>
internal static class FakeOdooApi
{
    private const int Uid = 2;
    private const string TicketModel = "helpdesk.ticket";

    private static readonly Dictionary<string, string> _TicketFields = new(StringComparer.Ordinal)
    {
        ["name"] = "char", ["description"] = "html", ["team_id"] = "many2one", ["partner_email"] = "char", ["partner_name"] = "char",
        ["priority"] = "selection", ["stage_id"] = "many2one", ["user_id"] = "many2one", ["create_date"] = "datetime"
    };

    private static readonly long[] _Teams = [1, 2];

    public static void Map(RouteGroupBuilder odoo, FakeServicesState state, FakeServicesOptions options)
    {
        odoo.MapPost("/jsonrpc", async (HttpRequest request) => await HandleAsync(request, state, options));
        odoo.MapGet("/tickets", () => Results.Json(state.Tickets.Reverse().Select(t => new
        {
            t.Id, t.CreatedAt, t.Model, t.Name, t.TeamId, PartnerEmail = t.Text("partner_email"), t.Description
        })));
        // Target of the tickets' "/web#id=…" links: the list is enough for the demo.
        odoo.MapGet("/web", () => Results.Text(string.Join('\n', state.Tickets.Reverse().Select(t => $"#{t.Id} {t.Name}")), "text/plain; charset=utf-8"));
    }

    private static async Task<IResult> HandleAsync(HttpRequest request, FakeServicesState state, FakeServicesOptions options)
    {
        JsonNode? root;
        try
        {
            root = await JsonNode.ParseAsync(request.Body);
        }
        catch (JsonException)
        {
            return Error(null, "werkzeug.exceptions.BadRequest", "400 Bad Request: Invalid JSON data");
        }

        var id = root?["id"]?.DeepClone();
        var parameters = root?["params"];
        var service = parameters?["service"]?.GetValue<string>();
        var method = parameters?["method"]?.GetValue<string>();
        var args = parameters?["args"] as JsonArray ?? [];
        return (service, method) switch
        {
            ("common", "version") => Result(id, new JsonObject
            {
                ["server_version"] = "17.0+e",
                ["server_version_info"] = new JsonArray(17, 0, 0, "final", 0, "e"),
                ["server_serie"] = "17.0",
                ["protocol_version"] = 1
            }),
            ("common", "login" or "authenticate") => Login(id, args, options),
            ("object", "execute_kw") => ExecuteKw(id, args, state, options),
            _ => Error(id, "builtins.NameError", $"Method not available {service}.{method}")
        };
    }

    private static IResult Login(JsonNode? id, JsonArray args, FakeServicesOptions options)
    {
        if (Arg(args, 0) != options.OdooDatabase)
            return UnknownDatabase(id, Arg(args, 0));
        // Odoo answers false (and not an error) when the login or the key is refused.
        return Result(id, Arg(args, 1) == options.OdooLogin && Arg(args, 2) == options.OdooKey ? JsonValue.Create(Uid) : JsonValue.Create(false));
    }

    private static IResult ExecuteKw(JsonNode? id, JsonArray args, FakeServicesState state, FakeServicesOptions options)
    {
        if (Arg(args, 0) != options.OdooDatabase)
            return UnknownDatabase(id, Arg(args, 0));
        var uid = args.Count > 1 && args[1] is JsonValue value && value.TryGetValue<int>(out var u) ? u : 0;
        if (uid != Uid || Arg(args, 2) != options.OdooKey)
            return Error(id, "odoo.exceptions.AccessDenied", "Access Denied");

        var model = Arg(args, 3);
        var method = Arg(args, 4);
        if (model != TicketModel)
            return Error(id, "odoo.exceptions.UserError", $"Object {model} doesn't exist");

        var positional = args.Count > 5 ? args[5] as JsonArray ?? [] : [];
        return method switch
        {
            "fields_get" => Result(id, new JsonObject(_TicketFields.Select(f =>
                KeyValuePair.Create<string, JsonNode?>(f.Key, new JsonObject { ["type"] = f.Value })))),
            "check_access_rights" => Result(id, JsonValue.Create(true)),
            "create" => Create(id, positional, state),
            _ => Error(id, "builtins.AttributeError", $"The method '{TicketModel}.{method}' does not exist")
        };
    }

    private static IResult Create(JsonNode? id, JsonArray positional, FakeServicesState state)
    {
        // create({...}) returns an id, create([{...}]) a list.
        var single = positional.Count > 0 && positional[0] is JsonObject;
        var batch = single ? [positional[0]!] : (positional.Count > 0 ? positional[0] as JsonArray : null)?.ToList() ?? [];
        if (batch.Count == 0 || batch.Any(v => v is not JsonObject))
            return Error(id, "builtins.TypeError", "create() missing 1 required positional argument: 'vals_list'");

        var created = new List<long>();
        foreach (var vals in batch.Cast<JsonObject>())
        {
            if (vals.Select(p => p.Key).FirstOrDefault(k => !_TicketFields.ContainsKey(k)) is { } unknown)
                return Error(id, "builtins.ValueError", $"Invalid field '{unknown}' on model '{TicketModel}'");
            if (vals["name"] is not JsonValue name || !name.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                return Error(id, "psycopg2.errors.NotNullViolation",
                    "null value in column \"name\" of relation \"helpdesk_ticket\" violates not-null constraint");
            if (vals["team_id"] is JsonValue team && (!team.TryGetValue<long>(out var teamId) || !_Teams.Contains(teamId)))
                return Error(id, "psycopg2.errors.ForeignKeyViolation",
                    "insert or update on table \"helpdesk_ticket\" violates foreign key constraint \"helpdesk_ticket_team_id_fkey\"");
            var values = vals.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value), StringComparer.Ordinal);
            created.Add(state.AddTicket(TicketModel, values));
        }

        return single ? Result(id, JsonValue.Create(created[0])) : Result(id, new JsonArray([.. created.Select(c => (JsonNode?)JsonValue.Create(c))]));
    }

    private static string? Arg(JsonArray args, int index) =>
        args.Count > index && args[index] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static IResult UnknownDatabase(JsonNode? id, string? database) =>
        Error(id, "psycopg2.OperationalError",
            $"connection to server at \"db\" (172.18.0.2), port 5432 failed: FATAL:  database \"{database}\" does not exist\n");

    private static IResult Result(JsonNode? id, JsonNode? result) =>
        Results.Text(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString(), "application/json");

    /// <summary>Error in Odoo's format: code 200, "Odoo Server Error", then the name and message of the Python exception.</summary>
    private static IResult Error(JsonNode? id, string name, string message) =>
        Results.Text(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = 200,
                ["message"] = "Odoo Server Error",
                ["data"] = new JsonObject
                {
                    ["name"] = name,
                    ["debug"] = $"Traceback (most recent call last):\n  File \"/usr/lib/python3/dist-packages/odoo/http.py\", line 1784, in _serve_db\n{name}: {message}\n",
                    ["message"] = message,
                    ["arguments"] = new JsonArray(message),
                    ["context"] = new JsonObject()
                }
            }
        }.ToJsonString(), "application/json");
}

/// <summary>
///     Fake outgoing webhook (Slack, Mattermost, GitLab or a homegrown service): keeps every call; a name starting with "fail" answers 500
///     (retry expected), with "refuse" 400 (no retry), anything else 200 "ok" like Slack.
/// </summary>
internal static class FakeWebhookApi
{
    public static void Map(RouteGroupBuilder webhooks, FakeServicesState state)
    {
        webhooks.MapPost("/{name}", async (string name, HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var raw = await reader.ReadToEndAsync();
            var status = name.StartsWith("fail", StringComparison.Ordinal) ? StatusCodes.Status500InternalServerError
                : name.StartsWith("refuse", StringComparison.Ordinal) ? StatusCodes.Status400BadRequest
                : StatusCodes.Status200OK;
            state.AddWebhookCall(new FakeWebhookCall(DateTimeOffset.UtcNow, name, request.Headers["X-Wilco-Event"].FirstOrDefault(),
                request.Headers["X-Wilco-Signature"].FirstOrDefault(), request.ContentType, raw, status,
                request.Headers["X-Wilco-Signature-V1"].FirstOrDefault(), request.Headers["X-Wilco-Timestamp"].FirstOrDefault()));
            return status switch
            {
                StatusCodes.Status500InternalServerError => Results.Text("Internal Server Error", "text/plain", statusCode: status),
                StatusCodes.Status400BadRequest => Results.Text("invalid_payload", "text/plain", statusCode: status),
                _ => Results.Text("ok", "text/plain")
            };
        });
        webhooks.MapGet("/messages", () => Results.Json(state.WebhookCalls.Reverse().Select(c => new { c.ReceivedAt, c.Path, c.Event, c.Status, c.Raw })));
    }
}

/// <summary>Fake Teams "Workflows" webhook: accepts an adaptive card (202, like Power Automate), refuses the rest (400).</summary>
internal static class FakeTeamsApi
{
    public static void Map(RouteGroupBuilder teams, FakeServicesState state)
    {
        teams.MapPost("/webhook", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var raw = await reader.ReadToEndAsync();
            JsonNode? payload;
            try
            {
                payload = JsonNode.Parse(raw);
            }
            catch (JsonException)
            {
                return Invalid("The request content is not valid JSON.");
            }

            var attachment = payload?["attachments"] is JsonArray { Count: > 0 } attachments ? attachments[0] : null;
            var card = attachment?["content"];
            if (payload?["type"]?.GetValue<string>() != "message"
                || attachment?["contentType"]?.GetValue<string>() != "application/vnd.microsoft.card.adaptive"
                || card?["type"]?.GetValue<string>() != "AdaptiveCard")
                return Invalid("Expected a message with an adaptive card attachment.");

            var blocks = card["body"] as JsonArray ?? [];
            string Block(int index) => blocks.Count > index ? blocks[index]?["text"]?.GetValue<string>() ?? "" : "";
            state.AddTeamsMessage(new FakeTeamsMessage(DateTimeOffset.UtcNow, Block(0), Block(1), raw));
            return Results.Accepted();
        });
        teams.MapGet("/messages", () => Results.Json(state.TeamsMessages.Reverse().Select(m => new { m.ReceivedAt, m.Title, m.Text })));
    }

    private static IResult Invalid(string message) =>
        Results.Json(new { error = new { code = "InvalidRequestContent", message } }, statusCode: StatusCodes.Status400BadRequest);
}
