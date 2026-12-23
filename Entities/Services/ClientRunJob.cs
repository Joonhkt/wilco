using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Job that follows a client's Semaphore task (pure core): its title, like the row in My actions, and the outcome of its step
///     from how the task ended.
/// </summary>
public static class ClientRunJob
{
    /// <summary>"Restart of the application services · Citadelle Assurances".</summary>
    public static string Title(string label, string clientName) => $"{label} · {clientName}";

    /// <summary>
    ///     Outcome of the step: succeeded, warning for a stopped task, failed otherwise (error, task not found) with Semaphore's
    ///     message or, failing that, its status in plain words.
    /// </summary>
    public static (JobState State, string? Message) Outcome(SemaphoreTaskStatus status, string? message) => status switch
    {
        SemaphoreTaskStatus.Success => (JobState.Ok, null),
        SemaphoreTaskStatus.Stopped => (JobState.Warning, TextRules.NullIfBlank(message) ?? ConnectorText.TaskStatus(status)),
        _ => (JobState.Error, TextRules.NullIfBlank(message) ?? ConnectorText.TaskStatus(status))
    };
}
