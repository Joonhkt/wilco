using System.Globalization;
using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Odoo JSON-RPC error: "Odoo Server Error" and the detail of the Python exception (name, message, trace).</summary>
internal sealed record OdooRpcError(int Code, string Message, string? Name, string? DetailMessage, string? Debug)
{
    /// <summary>Useful message: that of the Odoo exception ("Access Denied", "Invalid field…"), otherwise the generic message.</summary>
    public string Readable => string.IsNullOrWhiteSpace(DetailMessage) ? Message : DetailMessage.Trim();
}

/// <summary>Odoo server version (common.version).</summary>
internal sealed record OdooVersion(string ServerVersion, string? Serie);

/// <summary>
///     Pure core of Odoo's JSON-RPC payloads (POST {url}/jsonrpc): "call" requests of the common (version, login) and object
///     (execute_kw) services, reading of responses and errors in Odoo's format, link to a record.
/// </summary>
internal static class OdooJsonRpc
{
    private static readonly JsonSerializerOptions _Json = new() { PropertyNamingPolicy = null };
    private static readonly string[] _TypeAttribute = ["type"];

    /// <summary>JSON-RPC 2.0 "call" request: service, method and positional arguments.</summary>
    public static string Request(int id, string service, string method, params object?[] args) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "call",
            ["params"] = new Dictionary<string, object?> { ["service"] = service, ["method"] = method, ["args"] = args },
            ["id"] = id
        }, _Json);

    public static string Version(int id) => Request(id, "common", "version");

    /// <summary>common.login(database, login, API key): uid, or false if Odoo refuses.</summary>
    public static string Login(int id, string database, string login, string key) => Request(id, "common", "login", database, login, key);

    /// <summary>object.execute_kw(database, uid, key, model, method, args, kwargs).</summary>
    public static string ExecuteKw(int id, string database, int uid, string key, string model, string method, object?[] args,
        IReadOnlyDictionary<string, object?>? kwargs = null) =>
        Request(id, "object", "execute_kw", database, uid, key, model, method, args, kwargs ?? new Dictionary<string, object?>());

    /// <summary>Fields of the model, type only (also checks that the model exists and is readable).</summary>
    public static string FieldsGet(int id, string database, int uid, string key, string model) =>
        ExecuteKw(id, database, uid, key, model, "fields_get", [], new Dictionary<string, object?> { ["attributes"] = _TypeAttribute });

    /// <summary>Creation of a record from a single set of values (Odoo then returns its identifier).</summary>
    public static string Create(int id, string database, int uid, string key, string model, IReadOnlyDictionary<string, object?> values) =>
        ExecuteKw(id, database, uid, key, model, "create", [values]);

    /// <summary>Values of a ticket: subject and description, then the team and the requester's e-mail if they are set.</summary>
    public static Dictionary<string, object?> TicketValues(string subject, string descriptionHtml, int? teamId, string? requesterEmailField,
        string? requesterEmail)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = subject, ["description"] = descriptionHtml };
        if (teamId is { } team)
            values["team_id"] = team;
        if (!string.IsNullOrWhiteSpace(requesterEmailField) && !string.IsNullOrWhiteSpace(requesterEmail))
            values[requesterEmailField] = requesterEmail;
        return values;
    }

    /// <summary>Fields that the creation will use: to check on the model before counting on them.</summary>
    public static IReadOnlyList<string> UsedFields(int? teamId, string? requesterEmailField)
    {
        var fields = new List<string> { "name", "description" };
        if (teamId is not null)
            fields.Add("team_id");
        if (!string.IsNullOrWhiteSpace(requesterEmailField))
            fields.Add(requesterEmailField);
        return fields;
    }

    /// <summary>Response: Odoo result or error. JsonException / FormatException if it is not a JSON-RPC response.</summary>
    public static (JsonElement? Result, OdooRpcError? Error) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException(Messages.Odoo_Rpc_ObjectExpected);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var data = error.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : (JsonElement?)null;
            return (null, new OdooRpcError(
                error.TryGetProperty("code", out var code) && code.TryGetInt32(out var c) ? c : 0,
                JsonRead.Str(error, "message") ?? "Odoo Server Error",
                data is { } named ? JsonRead.Str(named, "name") : null,
                data is { } detailed ? JsonRead.Str(detailed, "message") : null,
                data is { } traced ? JsonRead.Str(traced, "debug") : null));
        }

        return root.TryGetProperty("result", out var result) ? (result.Clone(), null) : throw new FormatException(Messages.Odoo_Rpc_NoResult);
    }

    /// <summary>uid returned by common.login, or null when Odoo refuses the login or the key (it answers false).</summary>
    public static int? ReadUid(JsonElement result) => result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out var uid) && uid > 0 ? uid : null;

    /// <summary>Created identifier: an integer, or a list of one integer (creation from a list of values).</summary>
    public static long ReadCreatedId(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.Number && result.TryGetInt64(out var id))
            return id;
        if (result.ValueKind == JsonValueKind.Array && result.GetArrayLength() > 0 && result[0].TryGetInt64(out var first))
            return first;
        throw new FormatException(F(Messages.Odoo_Rpc_CreateIdUnreadable, result.GetRawText()));
    }

    public static OdooVersion ReadVersion(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && JsonRead.Str(result, "server_version") is { } version
            ? new OdooVersion(version, JsonRead.Str(result, "server_serie"))
            : throw new FormatException(F(Messages.Odoo_Rpc_VersionUnreadable, result.GetRawText()));

    /// <summary>Field names (keys of the fields_get response).</summary>
    public static IReadOnlySet<string> ReadFieldNames(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object
            ? result.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
            : throw new FormatException(Messages.Odoo_Rpc_FieldsUnreadable);

    /// <summary>
    ///     Link to the record in the Odoo UI, in the form "/web#id=…&amp;model=…" that all versions understand
    ///     (Odoo 17.2 and later redirect it to their "/odoo/…" addresses).
    /// </summary>
    public static string RecordUrl(string baseUrl, string model, long id) =>
        string.Create(CultureInfo.InvariantCulture, $"{baseUrl.TrimEnd('/')}/web#id={id}&model={Uri.EscapeDataString(model)}&view_type=form");
}
