using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Jobs seen "running" by a SignalR connection (pure core, tested): read again on reconnection, because their end pushed during the outage
///     is lost, and a restarted API does not push the jobs it marks "interrupted". Without this re-read, a page that follows a job
///     (page of a node in maintenance, card of a datacenter…) showed it as running until it was reloaded.
/// </summary>
public sealed class RunningJobsSeen(int capacity = 100)
{
    private readonly Lock _Lock = new();
    private readonly List<string> _Ids = [];

    /// <summary>New state received or started here: a running job is tracked, a finished job forgotten.</summary>
    public void Note(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        lock (_Lock)
        {
            _Ids.Remove(job.Id);
            if (job.IsFinished)
                return;
            _Ids.Add(job.Id);
            if (_Ids.Count > capacity)
                _Ids.RemoveRange(0, _Ids.Count - capacity);
        }
    }

    /// <summary>Job not found on re-read (purged): forgotten.</summary>
    public void Forget(string id)
    {
        lock (_Lock)
            _Ids.Remove(id);
    }

    /// <summary>Jobs to read again on reconnection, oldest first.</summary>
    public IReadOnlyList<string> Ids
    {
        get
        {
            lock (_Lock)
                return [.. _Ids];
        }
    }
}
