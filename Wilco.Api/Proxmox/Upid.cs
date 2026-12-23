using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Proxmox task identifier (hexadecimal values):
///     PVE "UPID:{node}:{pid}:{pstart}:{start}:{type}:{id}:{user}:";
///     PBS "UPID:{node}:{pid}:{pstart}:{number}:{start}:{type}:{id}:{user}:" (one more field).
/// </summary>
internal sealed record Upid(string Node, string Type, string? Id, string User, DateTimeOffset StartTime)
{
    /// <summary>Last Unix second that <see cref="DateTimeOffset" /> can read (31/12/9999).</summary>
    internal const long MaxUnixSeconds = 253_402_300_799;

    public static bool TryParse(string? value, [NotNullWhen(true)] out Upid? upid)
    {
        upid = null;
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("UPID:", StringComparison.Ordinal))
            return false;

        var parts = value.Split(':');
        if (parts.Length < 8 || string.IsNullOrEmpty(parts[1]))
            return false;

        // Ending with ":", a PVE UPID gives 9 pieces and a PBS UPID 10.
        var offset = parts.Length >= 10 ? 1 : 0;
        // Start time outside what DateTimeOffset can read (forged UPID): not a UPID, never an exception (500 error).
        if (!long.TryParse(parts[4 + offset], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var start) || start is < 0 or > MaxUnixSeconds)
            return false;

        var id = parts[6 + offset];
        upid = new Upid(parts[1], parts[5 + offset], string.IsNullOrEmpty(id) ? null : id, parts[7 + offset], DateTimeOffset.FromUnixTimeSeconds(start));
        return true;
    }
}

/// <summary>Translation of the Proxmox status of a finished task.</summary>
internal static class TaskStateMapper
{
    /// <summary>
    ///     Backup read session opened by a PBS client ("reader" type): "file-restore" opens one for each folder
    ///     browsed and closes it without finishing the protocol, hence a "connection error" at 0 s on each one; it is not a failure of
    ///     the backup. The status stays displayed, never counted as an error.
    /// </summary>
    public static bool IsClientSession(string? type) => string.Equals(type, "reader", StringComparison.Ordinal);

    /// <summary>"OK" → Ok; "WARNINGS: n" → Warning; "interrupted by signal" → Warning (stop requested); any other text → Error (except a PBS read session: Ok); running task → Running.</summary>
    public static TaskState From(string? status, string? exitStatus, string? type = null)
    {
        if (!string.Equals(status, "stopped", StringComparison.OrdinalIgnoreCase))
            return TaskState.Running;
        if (IsClientSession(type))
            return TaskState.Ok;
        // Interruption requested (Interrupt button → the task is stopped by signal): not a failure, kept visible (warning); the page
        // of the operation and the step of a job call it "Interrupted" (same rule, TaskExitRules).
        return TaskExitRules.Of(exitStatus) switch
        {
            TaskExit.Ok => TaskState.Ok,
            TaskExit.Error => TaskState.Error,
            _ => TaskState.Warning
        };
    }

    /// <summary>
    ///     Status of a task list: empty or absent while the task runs (/cluster/tasks), "RUNNING" with the current time as end
    ///     (/nodes/{n}/tasks?source=all), otherwise the exitstatus.
    /// </summary>
    public static TaskState FromListStatus(string? status, long? endTime, string? type = null) =>
        (endTime is null or 0 && string.IsNullOrEmpty(status)) || string.Equals(status, "RUNNING", StringComparison.OrdinalIgnoreCase)
            ? TaskState.Running
            : From("stopped", status, type);
}
