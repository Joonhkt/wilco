using Entities.Models;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Connectors;

/// <summary>
///     Whole log of a task that is over, or that waits for its confirmation: Semaphore writes the last lines about a second later. The log
///     is whole once two readings, a moment apart, say the same.
/// </summary>
internal static class SemaphoreLog
{
    /// <summary>Most readings of one log.</summary>
    private const int Readings = 4;

    private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(2);

    /// <summary>This long after the end of a task, its log no longer moves (margin for clocks that differ).</summary>
    private static readonly TimeSpan _Late = TimeSpan.FromMinutes(5);

    /// <summary>Lines of the log, and whether it is known to be whole (otherwise not to be kept).</summary>
    public static async Task<(IReadOnlyList<SemaphoreOutputLine> Lines, bool Whole)> GetWholeOutputAsync(this ISemaphoreClient semaphore, int projectId,
        SemaphoreTaskDto task, TimeProvider time, CancellationToken ct)
    {
        var lines = await semaphore.GetTaskOutputAsync(projectId, task.Id, ct);
        var whole = task.End is { } end && time.GetUtcNow() - end > _Late;
        for (var reading = 1; !whole && reading < Readings; reading++)
        {
            await Task.Delay(_Pause, time, ct);
            try
            {
                var again = await semaphore.GetTaskOutputAsync(projectId, task.Id, ct);
                whole = again.SequenceEqual(lines);
                lines = again;
            }
            catch (ApiException)
            {
                // What was already read stays; the next reading tells.
            }
        }

        return (lines, whole);
    }
}
