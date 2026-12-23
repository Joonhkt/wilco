namespace Wilco.Api.Services;

/// <summary>
///     Queue of work launched as a background task but executed one at a time, in the order it is queued: an erasure queued before a write
///     cannot run after it (VM OS). A failed work item does not block the following ones.
/// </summary>
internal sealed class SerialWork
{
    private readonly object _Lock = new();
    private Task _Last = Task.CompletedTask;

    /// <summary>Queues a work item after the previous ones; returns its task (never awaited by the service's callers).</summary>
    public Task Enqueue(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_Lock)
        {
            var next = _Last.ContinueWith(_ => Task.Run(work), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _Last = next.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return next;
        }
    }
}
