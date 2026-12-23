using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive: job steps and planner": schedule read from the API JSON (the datacenter of the tool,
///     never a passkey), and reply of an action on a job (what is done, its state, its number, the wait). Nothing is written here.
/// </summary>
public static partial class InfraMcpRules
{
    private static readonly JsonSerializerOptions _ScheduleJson = new(JsonSerializerDefaults.Web)
    {
        // A null member ("name", "steps", "when") is unreadable, as on the screen (model validation of the API).
        RespectNullableAnnotations = true, Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    ///     Schedule to create or edit: the body of POST /api/action-planner as JSON; the datacenter is the one given to the tool, the passkey
    ///     of the production arming is never taken (refused by MCP as on the screen without it). Null and the readable refusal if the JSON cannot be read.
    /// </summary>
    public static (ActionScheduleRequest? Request, string? Error) Schedule(string? json, string datacenterId)
    {
        try
        {
            // A null item of a list ("steps: [null]") is not covered by RespectNullableAnnotations: refused here.
            return JsonSerializer.Deserialize<ActionScheduleRequest>(json ?? "", _ScheduleJson) is { } request
                   && !request.Steps.Any(s => s is null || s.Groups?.Any(g => g is null) == true) && !request.NodeNames.Any(n => n is null)
                ? (request with { DatacenterId = datacenterId, Passkey = null }, null)
                : (null, string.Format(C, Messages.Mcp_SJobs_ScheduleInvalid, Messages.Mcp_SJobs_ScheduleNullItem));
        }
        catch (JsonException ex)
        {
            return (null, string.Format(C, Messages.Mcp_SJobs_ScheduleInvalid, ex.Message));
        }
    }

    /// <summary>Action done on a job (reply, step skipped or retried, what follows): what is done, the job and its state, its number, then how to wait.</summary>
    public static string JobAction(string what, JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var text = new StringBuilder(string.Format(C, Messages.Mcp_SJobs_JobAction, what, job.Title, ValueText(job.State)));
        if (job.OperationNumber is { Length: > 0 } number)
            text.Append(string.Format(C, Messages.Mcp_Op_Number, number));
        return text.Append(string.Format(C, Messages.Mcp_EcrVm_JobId, job.Id)).ToString();
    }
}
