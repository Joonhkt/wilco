using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Connectors;

/// <summary>
///     Pure core of the Semaphore REST API (v2.10 and later): reading of projects, templates (survey included),
///     environments, tasks and logs, and bodies of the write requests. The <c>password</c> and <c>secrets</c> fields of an
///     environment are never read. Reading an unexpected JSON: <see cref="JsonException" />, <see cref="InvalidOperationException" />
///     or <see cref="FormatException" />.
/// </summary>
internal static class SemaphoreJson
{
    // Type of a survey variable with masked input (password…).
    private const string SecretSurveyType = "secret";

    // Compact JSON, accented characters as is ("Éole Énergie", never their escape code): Semaphore (Go) only escapes HTML characters.
    private static readonly JsonSerializerOptions _Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IReadOnlyList<SemaphoreProjectDto> ReadProjects(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Array(document.RootElement).Select(p => new SemaphoreProjectDto { Id = Int(p, "id"), Name = JsonRead.StrOrNum(p, "name") ?? "" })
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static IReadOnlyList<SemaphoreTemplateDto> ReadTemplates(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Array(document.RootElement).Select(TemplateOf).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static SemaphoreTemplateDto ReadTemplate(string json)
    {
        using var document = JsonDocument.Parse(json);
        return TemplateOf(document.RootElement);
    }

    public static IReadOnlyList<SemaphoreEnvironmentDto> ReadEnvironments(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Array(document.RootElement).Select(EnvironmentOf).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static SemaphoreEnvironmentDto ReadEnvironment(string json)
    {
        using var document = JsonDocument.Parse(json);
        return EnvironmentOf(document.RootElement);
    }

    /// <summary>
    ///     Environment variables (<c>env</c> field, distinct from the extra variables) of an environment: carried over as is during
    ///     an update, so as not to erase them.
    /// </summary>
    public static string? ReadEnvironmentVariables(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonRead.StrOrNum(Object(document.RootElement), "env");
    }

    /// <summary>Tasks, most recent first (creation, then number).</summary>
    public static IReadOnlyList<SemaphoreTaskDto> ReadTasks(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Array(document.RootElement).Select(TaskOf).OrderByDescending(t => t.Created ?? DateTimeOffset.MinValue).ThenByDescending(t => t.Id).ToList();
    }

    public static SemaphoreTaskDto ReadTask(string json)
    {
        using var document = JsonDocument.Parse(json);
        return TaskOf(document.RootElement);
    }

    /// <summary>Log of a task, in chronological order (Semaphore's order breaks the tie between two lines with the same time).</summary>
    public static IReadOnlyList<SemaphoreOutputLine> ReadOutput(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Array(document.RootElement)
            .Select((line, index) => (Index: index, Line: new SemaphoreOutputLine { Time = Date(line, "time") ?? DateTimeOffset.MinValue, Output = JsonRead.StrOrNum(line, "output") ?? "" }))
            .OrderBy(l => l.Line.Time).ThenBy(l => l.Index).Select(l => l.Line).ToList();
    }

    /// <summary>Server version (<c>GET /api/info</c>: "v2.10.43"), null if absent.</summary>
    public static string? ReadVersion(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonRead.StrOrNum(Object(document.RootElement), "version");
    }

    /// <summary>Reason of a refusal: <c>error</c> (or <c>message</c>) field of the JSON, or short text; null otherwise.</summary>
    public static string? ReadError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? JsonRead.StrOrNum(document.RootElement, "error") ?? JsonRead.StrOrNum(document.RootElement, "message") : null;
        }
        catch (JsonException)
        {
            var text = body.Trim();
            return text.Length <= 300 && !text.Contains('<', StringComparison.Ordinal) ? text : null;
        }
    }

    /// <summary>Semaphore status → <see cref="SemaphoreTaskStatus" />; the rare terminal statuses (rejected, not executed) count as stopped.</summary>
    public static SemaphoreTaskStatus Status(string? value) => value switch
    {
        "waiting" or "waiting_confirmation" => SemaphoreTaskStatus.Waiting,
        "starting" => SemaphoreTaskStatus.Starting,
        "running" or "confirmed" => SemaphoreTaskStatus.Running,
        "success" => SemaphoreTaskStatus.Success,
        "error" => SemaphoreTaskStatus.Error,
        "stopping" => SemaphoreTaskStatus.Stopping,
        "stopped" or "rejected" or "not_executed" => SemaphoreTaskStatus.Stopped,
        _ => SemaphoreTaskStatus.Unknown
    };

    /// <summary>Extra variables as Semaphore expects them (compact JSON object); "{}" if empty.</summary>
    public static string NormalizeVars(string? json) => string.IsNullOrWhiteSpace(json) ? "{}" : ParseVars(json).ToJsonString(_Compact);

    /// <summary>
    ///     Variables of an environment completed by those of a run (which take precedence, key by key): what the task receives to run
    ///     the template with a client's environment. Null if there is no variable.
    /// </summary>
    public static string? MergeVars(string? environmentJson, string? extraVarsJson)
    {
        var merged = string.IsNullOrWhiteSpace(environmentJson) ? new JsonObject() : ParseVars(environmentJson);
        if (!string.IsNullOrWhiteSpace(extraVarsJson))
            foreach (var (key, value) in ParseVars(extraVarsJson).ToList())
                merged[key] = value?.DeepClone();
        return merged.Count == 0 ? null : merged.ToJsonString(_Compact);
    }

    /// <summary>
    ///     Body of <c>POST /api/project/{id}/tasks</c>: template, and extra variables (<c>environment</c> field, a JSON as a string) if there
    ///     are any, and the secret parameters (<c>secret</c> field). No "debug", no "dry run", no "diff".
    /// </summary>
    public static string TaskBody(int templateId, string? extraVarsJson, string? secretVarsJson = null)
    {
        var body = new JsonObject { ["template_id"] = templateId, ["debug"] = false, ["dry_run"] = false, ["diff"] = false };
        if (!string.IsNullOrWhiteSpace(extraVarsJson))
            body["environment"] = NormalizeVars(extraVarsJson);
        // Secret parameters: the task's "secret" field, kept encrypted by Semaphore and never returned by its API.
        if (!string.IsNullOrWhiteSpace(secretVarsJson))
            body["secret"] = NormalizeVars(secretVarsJson);
        return body.ToJsonString(_Compact);
    }

    /// <summary>Body of <c>POST /api/project/{id}/environment</c>: name, project, extra variables (<c>json</c>), no environment variable.</summary>
    public static string NewEnvironmentBody(int projectId, string name, string? extraVarsJson) =>
        new JsonObject { ["name"] = name, ["project_id"] = projectId, ["json"] = NormalizeVars(extraVarsJson), ["env"] = "{}" }.ToJsonString(_Compact);

    /// <summary>
    ///     Body of <c>PUT /api/project/{id}/environment/{envId}</c>: name and extra variables replaced, environment variables
    ///     (<c>env</c>) carried over; the secrets, absent from the body, are not touched.
    /// </summary>
    public static string UpdateEnvironmentBody(int projectId, int environmentId, string name, string? extraVarsJson, string? environmentVariables) =>
        new JsonObject
        {
            ["id"] = environmentId, ["name"] = name, ["project_id"] = projectId, ["json"] = NormalizeVars(extraVarsJson),
            ["env"] = string.IsNullOrWhiteSpace(environmentVariables) ? "{}" : environmentVariables
        }.ToJsonString(_Compact);

    /// <summary>
    ///     Body of the run of an OpenTofu template that stops after the plan (<c>params.auto_approve</c> false): Semaphore then waits for the
    ///     confirmation (status <c>waiting_confirmation</c>, then <c>…/confirm</c> or <c>…/reject</c>).
    /// </summary>
    public static string PlanTaskBody(int templateId, string? extraVarsJson)
    {
        var body = JsonNode.Parse(TaskBody(templateId, extraVarsJson))!.AsObject();
        body["params"] = new JsonObject { ["auto_approve"] = false, ["destroy"] = false };
        return body.ToJsonString(_Compact);
    }

    /// <summary>Body of <c>POST …/tasks/{id}/stop</c>: normal stop (the playbook receives the signal), not forced.</summary>
    public static string StopBody() => new JsonObject { ["force"] = false }.ToJsonString(_Compact);

    private static SemaphoreTemplateDto TemplateOf(JsonElement t) => new()
    {
        Id = Int(t, "id"),
        ProjectId = Int(t, "project_id"),
        Name = JsonRead.StrOrNum(t, "name") ?? "",
        Description = Blank(JsonRead.StrOrNum(t, "description")),
        Playbook = Blank(JsonRead.StrOrNum(t, "playbook")),
        App = Blank(JsonRead.StrOrNum(t, "app")),
        EnvironmentId = JsonRead.Int(t, "environment_id"),
        SurveyVars = t.TryGetProperty("survey_vars", out var vars) && vars.ValueKind == JsonValueKind.Array
            ? vars.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object).Select(v => new SemaphoreSurveyVar
            {
                Name = JsonRead.StrOrNum(v, "name") ?? "",
                Title = JsonRead.StrOrNum(v, "title") ?? "",
                Description = Blank(JsonRead.StrOrNum(v, "description")),
                Type = JsonRead.StrOrNum(v, "type") ?? "",
                Required = JsonRead.IsTrue(v, "required"),
                // The default value of a "secret" variable is a secret: never read.
                DefaultValue = JsonRead.StrOrNum(v, "type") == SecretSurveyType ? null : Blank(JsonRead.StrOrNum(v, "default_value")),
                Values = v.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array
                    ? values.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object)
                        .Select(c => new SemaphoreSurveyValue { Name = JsonRead.StrOrNum(c, "name") ?? "", Value = JsonRead.StrOrNum(c, "value") ?? "" }).ToList()
                    : []
            }).ToList()
            : []
    };

    // The "password" and "secrets" fields are never read.
    private static SemaphoreEnvironmentDto EnvironmentOf(JsonElement e) => new()
    {
        Id = Int(e, "id"), ProjectId = Int(e, "project_id"), Name = JsonRead.StrOrNum(e, "name") ?? "", ExtraVarsJson = Vars(JsonRead.StrOrNum(e, "json"))
    };

    private static SemaphoreTaskDto TaskOf(JsonElement t)
    {
        t = Object(t);
        var created = Date(t, "created");
        return new SemaphoreTaskDto
        {
            Id = Int(t, "id"),
            ProjectId = Int(t, "project_id"),
            TemplateId = Int(t, "template_id"),
            TemplateName = Blank(JsonRead.StrOrNum(t, "tpl_alias")),
            Status = Status(JsonRead.StrOrNum(t, "status")),
            AwaitsConfirmation = JsonRead.StrOrNum(t, "status") == "waiting_confirmation",
            Created = created,
            Start = Date(t, "start"),
            End = Date(t, "end"),
            Message = Blank(JsonRead.StrOrNum(t, "message")),
            ExtraVarsJson = Blank(JsonRead.StrOrNum(t, "environment")),
            EnvironmentId = JsonRead.Int(t, "environment_id"),
            User = Blank(JsonRead.StrOrNum(t, "user_name"))
        };
    }

    // Readable extra variables: a JSON object, "{}" if empty or unreadable (Semaphore would not refuse the task any less).
    private static string Vars(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return "{}";
        try
        {
            return ParseVars(json).ToJsonString(_Compact);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return "{}";
        }
    }

    private static JsonObject ParseVars(string json) =>
        JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("Variables Semaphore : objet JSON attendu.");

    private static IEnumerable<JsonElement> Array(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
            : root.ValueKind == JsonValueKind.Null
                ? []
                : throw new InvalidOperationException($"Tableau JSON attendu, reçu {root.ValueKind}.");

    private static JsonElement Object(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object ? root : throw new InvalidOperationException($"Objet JSON attendu, reçu {root.ValueKind}.");

    private static int Int(JsonElement e, string name) =>
        JsonRead.Int(e, name) ?? throw new InvalidOperationException($"Champ numérique « {name} » absent.");

    // Go's RFC 3339 timestamp; null, absent or Go's "zero" (0001-01-01): no date.
    private static DateTimeOffset? Date(JsonElement e, string name) =>
        JsonRead.StrOrNum(e, name) is { Length: > 0 } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) && date.Year > 1970
            ? date
            : null;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
