using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     State of the fake Guacamole: a "Clients" group, one subgroup per client of the fake Metz cluster (company name) with one
///     RDP connection per application server and SSH per database (and web server), an "Infrastructure" group and an empty "Labo" group (RDP in the
///     lab browser); session tokens of the service account; known accounts and their read permissions.
/// </summary>
public sealed class FakeGuacamoleState
{
    public const string DataSource = "mysql";

    /// <summary>Name of the group that receives the lab connections (created empty).</summary>
    public const string LaboGroupName = "Labo";

    /// <summary>Data sources of the account (the second, shared one is empty: like a "mysql-shared" extension).</summary>
    public static readonly IReadOnlyList<string> DataSources = [DataSource, "mysql-shared"];

    /// <summary>
    ///     Guacamole accounts of the demo, besides the service account: the Dev authentication person ("demo@local") and the
    ///     fictitious people (address of their local account).
    /// </summary>
    public static readonly IReadOnlyList<string> DemoUsers =
        ["demo@local", "sophie.laurent@example.com", "julie.martin@example.com", "karim.benali@example.com", "marc.dupuis@example.com"];

    /// <summary>
    ///     Domain of the demo company: each of its addresses has a Guacamole account (Guacamole plugged into the directory), the person
    ///     presenting included, whatever their name.
    /// </summary>
    public const string DemoDomain = "example.com";

    private readonly Lock _Lock = new();
    private readonly Dictionary<string, DateTimeOffset> _Tokens = new(StringComparer.Ordinal);
    private readonly List<FakeGuacamoleGroup> _Groups = [];
    private readonly List<FakeGuacamoleConnection> _Connections = [];
    private readonly HashSet<string> _Users = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _Readable = new(StringComparer.Ordinal);
    private readonly TimeSpan _Idle;
    private int _NextConnection = 1;

    public FakeGuacamoleState(FakeServicesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _Idle = options.GuacamoleTokenIdle;
        _Users.Add(options.GuacamoleUser);
        _Users.UnionWith(DemoUsers);
        Seed();
    }

    /// <summary>Number of logins of the service account (successful POST /api/tokens): the tests check that the token is reused.</summary>
    public int Logins { get; private set; }

    /// <summary>Number of session end requests (DELETE /api/tokens/{jeton}), token known or not: the tests check that a discarded token is returned.</summary>
    public int Logouts { get; private set; }

    /// <summary>Identifier of the "Labo" group.</summary>
    public string LaboGroupId { get; private set; } = "";

    /// <summary>Forgets all tokens (like a Guacamole restart): the next token is refused (403).</summary>
    public void ExpireTokens()
    {
        lock (_Lock)
            _Tokens.Clear();
    }

    /// <summary>Connections, identifier → name (demonstration "client" page), including those created through the API.</summary>
    public IReadOnlyDictionary<string, string> ConnectionNames
    {
        get
        {
            lock (_Lock)
                return _Connections.ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        }
    }

    /// <summary>Adds a Guacamole account (a test puts the signed-in person there; an unknown account gets 404).</summary>
    public void AddUser(string username)
    {
        lock (_Lock)
            _Users.Add(username);
    }

    /// <summary>Connections of a group, identifier → name.</summary>
    public IReadOnlyDictionary<string, string> ConnectionsIn(string groupId)
    {
        lock (_Lock)
            return _Connections.Where(c => c.Parent == groupId).ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
    }

    /// <summary>Written parameters of a connection (host, port, account, password…), null if it does not exist.</summary>
    public IReadOnlyDictionary<string, string>? ConnectionParameters(string id)
    {
        lock (_Lock)
            return _Connections.FirstOrDefault(c => c.Id == id)?.Parameters;
    }

    /// <summary>Connections an account can read (permissions given through the API), by identifier.</summary>
    public IReadOnlyList<string> ReadableBy(string username)
    {
        lock (_Lock)
            return _Readable.TryGetValue(username, out var ids) ? ids.Order(StringComparer.Ordinal).ToList() : [];
    }

    internal string Login()
    {
        lock (_Lock)
        {
            Logins++;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _Tokens[token] = DateTimeOffset.UtcNow;
            return token;
        }
    }

    /// <summary>Token known and used less than the idle timeout ago; each use extends it, like Guacamole.</summary>
    internal bool Touch(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return false;
        lock (_Lock)
        {
            var now = DateTimeOffset.UtcNow;
            if (!_Tokens.TryGetValue(token, out var last) || now - last > _Idle)
            {
                _Tokens.Remove(token);
                return false;
            }

            _Tokens[token] = now;
            return true;
        }
    }

    internal void Logout(string token)
    {
        lock (_Lock)
        {
            Logouts++;
            _Tokens.Remove(token);
        }
    }

    /// <summary>GET …/connections: object indexed by identifier, in Guacamole format.</summary>
    internal JsonObject Connections(string dataSource)
    {
        lock (_Lock)
        {
            if (dataSource != DataSource)
                return [];
            return new JsonObject(_Connections.Select(c => KeyValuePair.Create<string, JsonNode?>(c.Id, ToJson(c))));
        }
    }

    /// <summary>GET …/connections/{id}: the connection, without its parameters; null if it does not exist.</summary>
    internal JsonObject? Connection(string id)
    {
        lock (_Lock)
            return _Connections.FirstOrDefault(c => c.Id == id) is { } connection ? ToJson(connection) : null;
    }

    /// <summary>GET …/connectionGroups: object indexed by identifier (the "ROOT" root is not in it).</summary>
    internal JsonObject Groups(string dataSource)
    {
        lock (_Lock)
        {
            if (dataSource != DataSource)
                return [];
            return new JsonObject(_Groups.Select(g => KeyValuePair.Create<string, JsonNode?>(g.Id, new JsonObject
            {
                ["name"] = g.Name, ["identifier"] = g.Id, ["parentIdentifier"] = g.Parent, ["type"] = "ORGANIZATIONAL", ["activeConnections"] = 0,
                ["attributes"] = new JsonObject { ["max-connections"] = null, ["max-connections-per-user"] = null, ["enable-session-affinity"] = "" }
            })));
        }
    }

    /// <summary>
    ///     POST …/connections (null identifier) or PUT …/connections/{id}: same checks as the Guacamole JDBC extension (name non-empty
    ///     and unique in its group, known parent group, attributes present).
    /// </summary>
    internal FakeGuacamoleWrite Save(string? id, JsonObject body)
    {
        var name = Text(body["name"])?.Trim();
        var parent = Text(body["parentIdentifier"]) ?? "ROOT";
        var protocol = Text(body["protocol"]);
        if (body["attributes"] is not JsonObject)
            return FakeGuacamoleWrite.Fail(StatusCodes.Status500InternalServerError, "Unexpected internal error.", "INTERNAL_ERROR");
        if (string.IsNullOrEmpty(name))
            return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, "Connection names must not be blank.", "BAD_REQUEST");
        if (string.IsNullOrEmpty(protocol))
            return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, "Connection protocol must not be blank.", "BAD_REQUEST");
        var parameters = (body["parameters"] as JsonObject ?? [])
            .Where(p => p.Value is JsonValue)
            .ToDictionary(p => p.Key, p => Text(p.Value) ?? "", StringComparer.Ordinal);

        lock (_Lock)
        {
            var index = id is null ? -1 : _Connections.FindIndex(c => c.Id == id);
            if (id is not null && index < 0)
                return NotFound(id);
            // The service account, without administration rights, can only write in a group it knows.
            if (parent != "ROOT" && _Groups.All(g => g.Id != parent))
                return FakeGuacamoleWrite.Fail(StatusCodes.Status403Forbidden, "Permission denied.", "PERMISSION_DENIED");
            if (_Connections.Any(c => c.Parent == parent && c.Name == name && c.Id != id))
                return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, $"The connection \"{name}\" already exists.", "BAD_REQUEST");

            if (index >= 0)
            {
                _Connections[index] = _Connections[index] with { Name = name, Parent = parent, Protocol = protocol, Parameters = parameters };
                return FakeGuacamoleWrite.NoContent();
            }

            var created = new FakeGuacamoleConnection(NextId(), name, parent, protocol, 0, parameters);
            _Connections.Add(created);
            return FakeGuacamoleWrite.Ok(ToJson(created));
        }
    }

    /// <summary>DELETE …/connections/{id}: the connection and the permissions that target it.</summary>
    internal FakeGuacamoleWrite Delete(string id)
    {
        lock (_Lock)
        {
            if (_Connections.RemoveAll(c => c.Id == id) == 0)
                return NotFound(id);
            foreach (var readable in _Readable.Values)
                readable.Remove(id);
            return FakeGuacamoleWrite.NoContent();
        }
    }

    /// <summary>
    ///     PATCH …/users/{compte}/permissions: JSON Patch ("add" / "remove") on <c>/connectionPermissions/{id}</c>, value "READ".
    ///     Unknown account: 404; unknown connection: 403 (the service account only administers what it sees).
    /// </summary>
    internal FakeGuacamoleWrite Patch(string username, JsonArray operations)
    {
        lock (_Lock)
        {
            if (!_Users.Contains(username) && !username.EndsWith("@" + DemoDomain, StringComparison.OrdinalIgnoreCase))
                return NotFound(username);
            var changes = new List<(bool Add, string Id)>();
            foreach (var operation in operations)
            {
                var op = Text(operation?["op"]);
                var path = Text(operation?["path"]) ?? "";
                var value = Text(operation?["value"]);
                if (op is not ("add" or "remove"))
                    return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, $"Unsupported patch operation: \"{op}\"", "BAD_REQUEST");
                if (!path.StartsWith("/connectionPermissions/", StringComparison.Ordinal))
                    return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, $"Unsupported patch path: \"{path}\"", "BAD_REQUEST");
                if (value is not ("READ" or "UPDATE" or "DELETE" or "ADMINISTER"))
                    return FakeGuacamoleWrite.Fail(StatusCodes.Status400BadRequest, $"Invalid permission type: \"{value}\"", "BAD_REQUEST");
                var connection = path["/connectionPermissions/".Length..];
                if (_Connections.All(c => c.Id != connection))
                    return FakeGuacamoleWrite.Fail(StatusCodes.Status403Forbidden, "Permission denied.", "PERMISSION_DENIED");
                if (value == "READ")
                    changes.Add((op == "add", connection));
            }

            foreach (var (add, connection) in changes)
            {
                if (!_Readable.TryGetValue(username, out var readable))
                    _Readable[username] = readable = new HashSet<string>(StringComparer.Ordinal);
                if (add)
                    readable.Add(connection);
                else
                    readable.Remove(connection);
            }

            return FakeGuacamoleWrite.NoContent();
        }
    }

    private static FakeGuacamoleWrite NotFound(string identifier) =>
        FakeGuacamoleWrite.Fail(StatusCodes.Status404NotFound, $"Not found: \"{identifier}\"", "NOT_FOUND");

    private static string? Text(JsonNode? node) =>
        node is JsonValue value ? value.TryGetValue<string>(out var text) ? text : value.ToJsonString() : null;

    private static JsonObject ToJson(FakeGuacamoleConnection c) => new()
    {
        ["name"] = c.Name, ["identifier"] = c.Id, ["parentIdentifier"] = c.Parent, ["protocol"] = c.Protocol,
        ["attributes"] = new JsonObject
        {
            ["guacd-encryption"] = null, ["failover-only"] = null, ["weight"] = null, ["max-connections"] = null, ["guacd-hostname"] = null,
            ["guacd-port"] = null, ["max-connections-per-user"] = null
        },
        ["activeConnections"] = c.Active,
        ["lastActive"] = DateTimeOffset.UtcNow.AddHours(-int.Parse(c.Id, CultureInfo.InvariantCulture)).ToUnixTimeMilliseconds()
    };

    private string NextId() => (_NextConnection++).ToString(CultureInfo.InvariantCulture);

    private void Seed()
    {
        _Groups.Add(new FakeGuacamoleGroup("1", "Clients", "ROOT"));
        _Groups.Add(new FakeGuacamoleGroup("2", "Infrastructure", "ROOT"));
        foreach (var client in FakeMetzClients.All)
        {
            var group = (3 + client.Index).ToString(CultureInfo.InvariantCulture);
            _Groups.Add(new FakeGuacamoleGroup(group, client.Name, "1"));
            foreach (var vm in client.Vms)
                _Connections.Add(new FakeGuacamoleConnection(NextId(), $"{vm.Name} ({(vm.Windows ? "RDP" : "SSH")})", group, vm.Windows ? "rdp" : "ssh",
                    client.Index == 0 && vm.Windows ? 1 : 0));
        }

        LaboGroupId = (3 + FakeMetzClients.All.Count).ToString(CultureInfo.InvariantCulture);
        _Groups.Add(new FakeGuacamoleGroup(LaboGroupId, LaboGroupName, "ROOT"));
        _Connections.Add(new FakeGuacamoleConnection(NextId(), "docker1 (SSH)", "2", "ssh", 0));
        _Connections.Add(new FakeGuacamoleConnection(NextId(), "metz-pve-01 (SSH)", "2", "ssh", 0));
    }
}

internal sealed record FakeGuacamoleGroup(string Id, string Name, string Parent);

/// <summary>Connection of the fake Guacamole; its parameters (host, account, password…) are never returned by the API, like Guacamole.</summary>
internal sealed record FakeGuacamoleConnection(string Id, string Name, string Parent, string Protocol, int Active,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>Response to a write on the fake Guacamole: status, body (created connection) or error in Guacamole format.</summary>
internal sealed record FakeGuacamoleWrite(int Status, JsonObject? Body = null, string? Message = null, string? Type = null)
{
    public static FakeGuacamoleWrite Ok(JsonObject body) => new(StatusCodes.Status200OK, body);
    public static FakeGuacamoleWrite NoContent() => new(StatusCodes.Status204NoContent);
    public static FakeGuacamoleWrite Fail(int status, string message, string type) => new(status, null, message, type);
}

/// <summary>
///     /guacamole routes of the fake Guacamole, in the format of the Guacamole 1.5 REST API: <c>POST /api/tokens</c> (username /
///     password form; 403 INVALID_CREDENTIALS otherwise), <c>DELETE /api/tokens/{jeton}</c>, connections and groups of a source
///     (token in the <c>token</c> parameter or the <c>Guacamole-Token</c> header; 403 PERMISSION_DENIED if unknown or expired); for writing
///     (lab RDP): creation (identifier returned), update and deletion of a connection (204), permissions of an account (JSON Patch,
///     204; unknown account: 404 NOT_FOUND). The <c>/guacamole/</c> page plays the web client: it displays the connection designated by the link
///     <c>#/client/…</c>.
/// </summary>
internal static class FakeGuacamoleApi
{
    public static void Map(RouteGroupBuilder guacamole, FakeGuacamoleState state, FakeServicesOptions options)
    {
        // Interface languages, public (read by the sign-in page): the "Address" step of the wizard checks there that Guacamole responds.
        guacamole.MapGet("/api/languages", () => Json(new JsonObject { ["de"] = "Deutsch", ["en"] = "English", ["fr"] = "Français" }));
        guacamole.MapPost("/api/tokens", async (HttpRequest request) =>
        {
            var form = request.HasFormContentType ? await request.ReadFormAsync() : null;
            if (form is null || form["username"] != options.GuacamoleUser || form["password"] != options.GuacamolePassword)
                return Error(StatusCodes.Status403Forbidden, "Invalid login.", "INVALID_CREDENTIALS");
            return Json(new JsonObject
            {
                ["authToken"] = state.Login(), ["username"] = options.GuacamoleUser, ["dataSource"] = FakeGuacamoleState.DataSource,
                ["availableDataSources"] = new JsonArray([.. FakeGuacamoleState.DataSources.Select(d => (JsonNode)d)])
            });
        });
        guacamole.MapDelete("/api/tokens/{token}", (string token) =>
        {
            state.Logout(token);
            return Results.NoContent();
        });
        guacamole.MapGet("/api/session/data/{dataSource}/connections", (string dataSource, HttpRequest request) =>
            Authorized(state, dataSource, request, () => Json(state.Connections(dataSource))));
        guacamole.MapGet("/api/session/data/{dataSource}/connectionGroups", (string dataSource, HttpRequest request) =>
            Authorized(state, dataSource, request, () => Json(state.Groups(dataSource))));
        guacamole.MapGet("/api/session/data/{dataSource}/connections/{id}", (string dataSource, string id, HttpRequest request) =>
            Authorized(state, dataSource, request, () => dataSource == FakeGuacamoleState.DataSource && state.Connection(id) is { } connection
                ? Json(connection)
                : Error(StatusCodes.Status404NotFound, $"Not found: \"{id}\"", "NOT_FOUND")));

        // Writes (lab): only the "mysql" source accepts them, like a JDBC extension; the shared source is read only.
        guacamole.MapPost("/api/session/data/{dataSource}/connections", async (string dataSource, HttpRequest request) =>
            await WriteAsync(state, dataSource, request, async () => await BodyAsync<JsonObject>(request) is { } body
                ? Reply(state.Save(null, body))
                : Error(StatusCodes.Status400BadRequest, "Invalid connection.", "BAD_REQUEST")));
        guacamole.MapPut("/api/session/data/{dataSource}/connections/{id}", async (string dataSource, string id, HttpRequest request) =>
            await WriteAsync(state, dataSource, request, async () => await BodyAsync<JsonObject>(request) is { } body
                ? Reply(state.Save(id, body))
                : Error(StatusCodes.Status400BadRequest, "Invalid connection.", "BAD_REQUEST")));
        guacamole.MapDelete("/api/session/data/{dataSource}/connections/{id}", async (string dataSource, string id, HttpRequest request) =>
            await WriteAsync(state, dataSource, request, () => Task.FromResult(Reply(state.Delete(id)))));
        guacamole.MapMethods("/api/session/data/{dataSource}/users/{username}/permissions", ["PATCH"],
            async (string dataSource, string username, HttpRequest request) =>
                await WriteAsync(state, dataSource, request, async () => await BodyAsync<JsonArray>(request) is { } operations
                    ? Reply(state.Patch(username, operations))
                    : Error(StatusCodes.Status400BadRequest, "Invalid patch.", "BAD_REQUEST")));

        // The web client: the fragment (#/client/…) never reaches the server, the page reads it itself.
        guacamole.MapGet("/", () => Results.Content(ClientPage(state), "text/html; charset=utf-8"));
    }

    private static IResult Authorized(FakeGuacamoleState state, string dataSource, HttpRequest request, Func<IResult> read)
    {
        var token = request.Query["token"].FirstOrDefault() ?? request.Headers["Guacamole-Token"].FirstOrDefault();
        if (!state.Touch(token))
            return Error(StatusCodes.Status403Forbidden, "Permission Denied.", "PERMISSION_DENIED");
        return FakeGuacamoleState.DataSources.Contains(dataSource)
            ? read()
            : Error(StatusCodes.Status404NotFound, $"No such data source: \"{dataSource}\"", "NOT_FOUND");
    }

    private static async Task<IResult> WriteAsync(FakeGuacamoleState state, string dataSource, HttpRequest request, Func<Task<IResult>> write)
    {
        var token = request.Query["token"].FirstOrDefault() ?? request.Headers["Guacamole-Token"].FirstOrDefault();
        if (!state.Touch(token))
            return Error(StatusCodes.Status403Forbidden, "Permission Denied.", "PERMISSION_DENIED");
        if (!FakeGuacamoleState.DataSources.Contains(dataSource))
            return Error(StatusCodes.Status404NotFound, $"No such data source: \"{dataSource}\"", "NOT_FOUND");
        return dataSource == FakeGuacamoleState.DataSource ? await write() : Error(StatusCodes.Status403Forbidden, "Permission denied.", "PERMISSION_DENIED");
    }

    private static async Task<T?> BodyAsync<T>(HttpRequest request) where T : JsonNode
    {
        try
        {
            return await JsonNode.ParseAsync(request.Body) as T;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Reply(FakeGuacamoleWrite write) => write switch
    {
        { Status: StatusCodes.Status204NoContent } => Results.NoContent(),
        { Body: { } body } => Json(body),
        _ => Error(write.Status, write.Message ?? "", write.Type ?? "INTERNAL_ERROR")
    };

    private static IResult Error(int status, string message, string type) =>
        Results.Text(new JsonObject
        {
            ["message"] = message,
            ["translatableMessage"] = new JsonObject { ["key"] = "APP.TEXT_UNTRANSLATED", ["variables"] = new JsonObject { ["MESSAGE"] = message } },
            ["statusCode"] = null, ["expected"] = null, ["type"] = type
        }.ToJsonString(FakeJson.Options), "application/json", statusCode: status);

    private static IResult Json(JsonNode json) => Results.Text(json.ToJsonString(FakeJson.Options), "application/json");

    private static string ClientPage(FakeGuacamoleState state)
    {
        var names = JsonSerializer.Serialize(state.ConnectionNames);
        return $$"""
                 <!doctype html>
                 <html lang="fr">
                 <head><meta charset="utf-8"><title>Faux Guacamole</title>
                 <style>body{font-family:system-ui,sans-serif;margin:3rem;color:#1f2937}h1{font-size:1.4rem}code{background:#f3f4f6;padding:.1rem .3rem}</style>
                 </head>
                 <body>
                 <h1>Faux Guacamole (démonstration)</h1>
                 <p id="connexion">Aucune connexion demandée : ouvrez un lien « Ouvrir » (espace Clients) ou « RDP » (labo) depuis wilco.</p>
                 <p>Le vrai Guacamole demanderait ici votre compte, puis ouvrirait la session RDP ou SSH dans cet onglet (pour une VM du labo, avec son mot de passe déjà rempli).</p>
                 <script>
                 const names = {{names}};
                 function show() {
                   const match = location.hash.match(/^#\/client\/(.+)$/);
                   if (!match) return;
                   try {
                     const [id, type, source] = atob(decodeURIComponent(match[1])).split('\0');
                     document.getElementById('connexion').textContent =
                       'Faux Guacamole : connexion « ' + (names[id] || id) + ' » (identifiant ' + id + ', type ' + type + ', source ' + source + ').';
                   } catch (e) {
                     document.getElementById('connexion').textContent = 'Lien illisible : ' + match[1];
                   }
                 }
                 window.addEventListener('hashchange', show);
                 show();
                 </script>
                 </body>
                 </html>
                 """;
    }
}
