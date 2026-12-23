namespace Wilco.Api.Services;

/// <summary>
///     Bounded wait for work that is not cut off (apt on a node): at the timeout, the caller stops waiting and the work
///     continues; cancellation by the caller stops the wait, never the work.
/// </summary>
internal static class BoundedWait
{
    /// <returns>True if the work finished within the time limit (successfully or not); false if it is still running.</returns>
    public static async Task<bool> FinishedWithinAsync(Task work, TimeSpan limit, TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(limit, time, stop.Token);
        var first = await Task.WhenAny(work, delay);
        await stop.CancelAsync();
        ct.ThrowIfCancellationRequested();
        return first == work;
    }
}
