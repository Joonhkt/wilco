namespace Entities.Services;

/// <summary>Outcome of a finished Proxmox task, read in its exitstatus.</summary>
public enum TaskExit
{
    Ok,

    /// <summary>"WARNINGS: n".</summary>
    Warnings,

    /// <summary>"interrupted by signal": stopped on request (Stop button, interruption), neither succeeded nor failed.</summary>
    Interrupted,
    Error
}

/// <summary>
///     Single rule for the outcome of a Proxmox task (OK, warnings, interrupted, error), shared by the task tracking, the step of a
///     job, the page of an operation and the log: a stopped backup is never "Succeeded".
/// </summary>
public static class TaskExitRules
{
    /// <summary>Proxmox text of a task stopped by a signal.</summary>
    public const string InterruptedBySignal = "interrupted by signal";

    /// <summary>Task stopped by a signal ("interrupted by signal", also at the end of "Backup of VM 109 failed - interrupted by signal").</summary>
    public static bool IsInterrupted(string? exitStatus) => exitStatus?.Contains(InterruptedBySignal, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Outcome of an exitstatus: "OK" → Ok; stopped by signal → Interrupted; "WARNINGS: n" → Warnings; any other text → Error.</summary>
    public static TaskExit Of(string? exitStatus) =>
        string.Equals(exitStatus, "OK", StringComparison.Ordinal) ? TaskExit.Ok
        : IsInterrupted(exitStatus) ? TaskExit.Interrupted
        : exitStatus?.StartsWith("WARNINGS", StringComparison.OrdinalIgnoreCase) == true ? TaskExit.Warnings
        : TaskExit.Error;
}
