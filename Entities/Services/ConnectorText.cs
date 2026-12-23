using System.Text.Encodings.Web;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Labels of the connectors of the Clients space: status of a Semaphore task, state of an Uptime Kuma monitor.</summary>
public static class ConnectorText
{
    // Human reading: indented, accents as is ("Éole Énergie", never their JSON escape code).
    private static readonly JsonSerializerOptions _Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string TaskStatus(SemaphoreTaskStatus status) => status switch
    {
        SemaphoreTaskStatus.Waiting => Messages.Connector_TaskStatus_Waiting,
        SemaphoreTaskStatus.Starting => Messages.Connector_TaskStatus_Starting,
        SemaphoreTaskStatus.Running => Messages.Connector_TaskStatus_Running,
        SemaphoreTaskStatus.Success => Messages.Connector_TaskStatus_Success,
        SemaphoreTaskStatus.Error => Messages.Connector_TaskStatus_Error,
        SemaphoreTaskStatus.Stopping => Messages.Connector_TaskStatus_Stopping,
        SemaphoreTaskStatus.Stopped => Messages.Connector_TaskStatus_Stopped,
        _ => Messages.Connector_TaskStatus_Unknown
    };

    public static string UptimeStatus(UptimeStatus status) => status switch
    {
        Models.UptimeStatus.Up => Messages.Connector_Uptime_Up,
        Models.UptimeStatus.Down => Messages.Connector_Uptime_Down,
        Models.UptimeStatus.Pending => Messages.Connector_Uptime_Pending,
        Models.UptimeStatus.Maintenance => Messages.Connector_Uptime_Maintenance,
        _ => Messages.Connector_Uptime_Unknown
    };

    /// <summary>JSON variables (environment, task launch) indented for reading; the text as is if it is not JSON.</summary>
    public static string PrettyJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return "";
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, _Pretty);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    /// <summary>Variables to show: neither empty, nor an empty object.</summary>
    public static bool HasVars(string? json) => !string.IsNullOrWhiteSpace(json) && json.Trim() is not ("{}" or "null");

    /// <summary>
    ///     Duration of a Semaphore task ("2 min 05 s"): from its start to its end, or to <paramref name="now" /> if still running; "—"
    ///     if it has not started.
    /// </summary>
    public static string Duration(SemaphoreTaskDto task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        return JobRules.Elapsed(task.Start, task.End, now);
    }
}
