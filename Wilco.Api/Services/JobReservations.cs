namespace Wilco.Api.Services;

/// <summary>
///     Reservations (VM ID, address) held by a started job: returned at the latest at the end of the job, whatever step was reached.
///     Without this, a reservation that only the creation step returns stayed taken until restart when an earlier step failed
///     (download of the drivers or the template) or when the job was interrupted before the creation.
/// </summary>
internal sealed class JobReservations<T>(Action<T> release) where T : notnull
{
    private readonly Lock _Gate = new();
    private readonly Dictionary<string, HashSet<T>> _ByJob = new(StringComparer.Ordinal);

    /// <summary>The job holds these reservations; already finished (very short job): returned right away.</summary>
    public void Track(string jobId, IEnumerable<T> keys, bool finished)
    {
        var held = keys.ToHashSet();
        if (!finished)
        {
            lock (_Gate)
                _ByJob[jobId] = held;
            return;
        }

        foreach (var key in held)
            release(key);
    }

    /// <summary>Reservation returned by its step (creation posted or refused): the end of the job will no longer touch it (it may belong to another
    /// since).</summary>
    public void Forget(T key)
    {
        lock (_Gate)
        {
            foreach (var held in _ByJob.Values)
                held.Remove(key);
        }
    }

    /// <summary>End of the job: what it still held is returned.</summary>
    public void Finished(string jobId)
    {
        HashSet<T>? left;
        lock (_Gate)
            _ByJob.Remove(jobId, out left);
        foreach (var key in left ?? [])
            release(key);
    }
}
