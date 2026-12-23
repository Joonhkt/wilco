using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Connectors;

/// <summary>Token of a Guacamole session (<c>POST /api/tokens</c>): token, main data source and available sources.</summary>
internal sealed record GuacamoleToken(string AuthToken, string DataSource, IReadOnlyList<string> AvailableDataSources)
{
    /// <summary>The token is never displayed, even in the logs.</summary>
    public override string ToString() => $"Jeton Guacamole ({DataSource})";
}

/// <summary>Guacamole API error: message and type (INVALID_CREDENTIALS, PERMISSION_DENIED, NOT_FOUND…).</summary>
internal sealed record GuacamoleError(string? Message, string? Type);

/// <summary>
///     Pure core of the Guacamole REST API (1.x): session token, connections and connection groups (objects indexed by identifier),
///     errors, link that opens a connection in the web client; for writes (lab), body of an RDP connection and JSON Patch of the
///     permissions of an account.
/// </summary>
internal static class GuacamoleJson
{
    /// <summary>Root group of Guacamole (absent from the list of groups).</summary>
    public const string Root = "ROOT";

    /// <summary>Separator of a group path ("Clients › Example").</summary>
    private const string PathSeparator = " › ";

    /// <summary>
    ///     Connection groups (<c>GET …/connectionGroups</c>) with their path from the root, sorted by path. A parent that cannot be found
    ///     (group not visible to the account) stops the path; a loop too.
    /// </summary>
    public static IReadOnlyList<GuacamoleGroupDto> ReadGroups(string groupsJson)
    {
        var groups = Objects(groupsJson).Select(g => new GuacamoleGroupDto
        {
            Identifier = JsonRead.StrOrNum(g.Value, "identifier") ?? g.Key, Name = JsonRead.StrOrNum(g.Value, "name") ?? g.Key, ParentIdentifier = JsonRead.StrOrNum(g.Value, "parentIdentifier")
        }).ToList();
        var byId = groups.GroupBy(g => g.Identifier, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return groups.Select(g => g with { Path = PathOf(g, byId) })
            .OrderBy(g => g.Path, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Identifier, StringComparer.Ordinal).ToList();
    }

    /// <summary>A connection (<c>GET …/connections/{id}</c>, or the response of a creation): the object alone, without its parameters.</summary>
    public static GuacamoleConnectionDto ReadConnection(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || JsonRead.StrOrNum(root, "identifier") is not { Length: > 0 } identifier)
            throw new InvalidOperationException("Connexion Guacamole sans identifiant.");
        return new GuacamoleConnectionDto
        {
            Identifier = identifier,
            Name = JsonRead.StrOrNum(root, "name") ?? identifier,
            Protocol = JsonRead.StrOrNum(root, "protocol") ?? "",
            ParentIdentifier = JsonRead.StrOrNum(root, "parentIdentifier"),
            ActiveConnections = root.TryGetProperty("activeConnections", out var active) && active.TryGetInt32(out var count) ? count : 0
        };
    }

    /// <summary>
    ///     Body of an RDP connection (<c>POST …/connections</c> or <c>PUT …/connections/{id}</c>), in the format of the Guacamole interface:
    ///     parameters and attributes as text (an update replaces everything: each parameter is therefore always sent).
    /// </summary>
    public static string ConnectionBody(GuacamoleRdpConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var body = new JsonObject();
        if (connection.Identifier is { } identifier)
            body["identifier"] = identifier;
        body["parentIdentifier"] = connection.ParentIdentifier;
        body["name"] = connection.Name;
        body["protocol"] = "rdp";
        body["parameters"] = new JsonObject
        {
            ["hostname"] = connection.Hostname,
            ["port"] = connection.Port.ToString(CultureInfo.InvariantCulture),
            ["username"] = connection.Username,
            ["password"] = connection.Password,
            ["security"] = connection.Security,
            ["ignore-cert"] = connection.IgnoreCert ? "true" : ""
        };
        // Guacamole reads these attributes on each write (absent: internal error); empty: the default values.
        body["attributes"] = new JsonObject
        {
            ["max-connections"] = "", ["max-connections-per-user"] = "", ["weight"] = "", ["failover-only"] = "", ["guacd-port"] = "",
            ["guacd-encryption"] = "", ["guacd-hostname"] = ""
        };
        return body.ToJsonString();
    }

    /// <summary>
    ///     JSON Patch of the permissions of an account (<c>PATCH …/users/{compte}/permissions</c>): adds or removes the read permission ("READ") of a
    ///     connection, path <c>/connectionPermissions/{id}</c>.
    /// </summary>
    public static string ReadPermissionPatch(string connectionIdentifier, bool read) =>
        new JsonArray(new JsonObject
        {
            ["op"] = read ? "add" : "remove", ["path"] = "/connectionPermissions/" + connectionIdentifier, ["value"] = "READ"
        }).ToJsonString();

    public static GuacamoleToken ReadToken(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var token = JsonRead.StrOrNum(root, "authToken");
        var dataSource = JsonRead.StrOrNum(root, "dataSource");
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(dataSource))
            throw new InvalidOperationException("Réponse de /api/tokens sans authToken ni dataSource.");
        var available = root.TryGetProperty("availableDataSources", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList()
            : [dataSource];
        return new GuacamoleToken(token, dataSource, available);
    }

    /// <summary>
    ///     Connections (<c>GET …/connections</c>) with the name of their parent group (<c>GET …/connectionGroups</c>), sorted by group then
    ///     by name; a "ROOT" parent (root) has no group name.
    /// </summary>
    public static IReadOnlyList<GuacamoleConnectionDto> ReadConnections(string connectionsJson, string groupsJson)
    {
        var groups = Objects(groupsJson).ToDictionary(g => JsonRead.StrOrNum(g.Value, "identifier") ?? g.Key, g => JsonRead.StrOrNum(g.Value, "name"), StringComparer.Ordinal);
        return Objects(connectionsJson).Select(c =>
            {
                var parent = JsonRead.StrOrNum(c.Value, "parentIdentifier");
                return new GuacamoleConnectionDto
                {
                    Identifier = JsonRead.StrOrNum(c.Value, "identifier") ?? c.Key,
                    Name = JsonRead.StrOrNum(c.Value, "name") ?? c.Key,
                    Protocol = JsonRead.StrOrNum(c.Value, "protocol") ?? "",
                    ParentIdentifier = parent,
                    GroupName = parent is null or Root ? null : groups.GetValueOrDefault(parent),
                    ActiveConnections = c.Value.TryGetProperty("activeConnections", out var active) && active.TryGetInt32(out var count) ? count : 0
                };
            })
            .OrderBy(c => c.GroupName ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Number of connection groups (root excluded).</summary>
    public static int CountGroups(string groupsJson) => Objects(groupsJson).Count();

    /// <summary>Error in the Guacamole format (<c>{"message": …, "type": …}</c>), null if the body is not one.</summary>
    public static GuacamoleError? ReadError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? new GuacamoleError(JsonRead.StrOrNum(document.RootElement, "message"), JsonRead.StrOrNum(document.RootElement, "type"))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Link that opens a connection in the Guacamole web client: <c>{base}/#/client/{id}</c>, the identifier being
    ///     "identifier NUL c NUL source" encoded in base64 then for the URL (as the Guacamole interface does). Without a token: the
    ///     person authenticates with their own account.
    /// </summary>
    public static string ClientUrl(string baseUrl, string identifier, string dataSource)
    {
        var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{identifier}\0c\0{dataSource}"));
        return $"{baseUrl.Trim().TrimEnd('/')}/#/client/{Uri.EscapeDataString(raw)}";
    }

    // Guacamole returns an object indexed by identifier ({"1": {...}, "2": {...}}); an array is also accepted.
    private static IEnumerable<KeyValuePair<string, JsonElement>> Objects(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = root.ValueKind switch
        {
            JsonValueKind.Object => root.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object)
                .Select(p => KeyValuePair.Create(p.Name, p.Value.Clone())),
            JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                .Select(e => KeyValuePair.Create(JsonRead.StrOrNum(e, "identifier") ?? "", e.Clone())),
            _ => throw new InvalidOperationException($"Objet JSON attendu, reçu {root.ValueKind}.")
        };
        return items.ToList();
    }

    private static string PathOf(GuacamoleGroupDto group, IReadOnlyDictionary<string, GuacamoleGroupDto> byId)
    {
        var names = new List<string> { group.Name };
        var seen = new HashSet<string>(StringComparer.Ordinal) { group.Identifier };
        var parent = group.ParentIdentifier;
        while (parent is not null && parent != Root && seen.Add(parent) && byId.TryGetValue(parent, out var next))
        {
            names.Insert(0, next.Name);
            parent = next.ParentIdentifier;
        }

        return string.Join(PathSeparator, names);
    }
}
