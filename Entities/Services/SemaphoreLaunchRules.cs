using Entities.Models;

namespace Entities.Services;

/// <summary>Task launched without a clear answer from Semaphore: which one of its tasks is it, and until when it may still appear.</summary>
public static class SemaphoreLaunchRules
{
    /// <summary>Tasks read again to find the launched one (most a Semaphore list gives).</summary>
    public const int Searched = 200;

    /// <summary>Clock difference accepted between wilco and Semaphore.</summary>
    private static readonly TimeSpan _Drift = TimeSpan.FromMinutes(1);

    /// <summary>Beyond this, a task still absent from Semaphore was never created.</summary>
    private static readonly TimeSpan _Window = TimeSpan.FromMinutes(10);

    /// <summary>First task of the template created since the launch, for the same target, that no other launch already holds; null: not seen.</summary>
    /// <param name="tasks">Tasks read in Semaphore.</param>
    /// <param name="templateId">Template launched.</param>
    /// <param name="since">Time of the launch.</param>
    /// <param name="known">Numbers already attached to another launch.</param>
    /// <param name="isTarget">Does the task carry the variables of the launch?</param>
    public static SemaphoreTaskDto? Find(IEnumerable<SemaphoreTaskDto> tasks, int templateId, DateTimeOffset since, IReadOnlySet<int> known,
        Func<SemaphoreTaskDto, bool> isTarget) =>
        tasks.Where(t => t.TemplateId == templateId && t.Created >= since - _Drift && !known.Contains(t.Id) && isTarget(t)).MinBy(t => t.Id);

    /// <summary>May the task still appear in Semaphore?</summary>
    public static bool MayAppear(DateTimeOffset since, DateTimeOffset now) => now - since < _Window;
}
