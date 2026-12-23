namespace Wilco.Api.Services;

/// <summary>
///     Accounting of the shells of a node through the maintenance key: the slot of a session is reserved BEFORE the terminal is
///     opened, test and reservation under a single lock (parallel openings do not exceed the limit), released only once whatever
///     the path (end, abandon, deadline, exception); and the deadline of each session not yet connected by the browser: at the set
///     time, it is closed without waiting for another opening.
/// </summary>
internal sealed class NodeShellLedger(TimeProvider time)
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, int> _PerUser = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _Slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ITimer> _Deadlines = new(StringComparer.Ordinal);

    /// <summary>Slots held by this person.</summary>
    public int Count(string userId)
    {
        lock (_Lock)
            return _PerUser.GetValueOrDefault(userId);
    }

    /// <summary>
    ///     Reserves the slot <paramref name="slot" /> if the person holds fewer than <paramref name="max" />; otherwise false and the number held.
    /// </summary>
    public bool TryReserve(string slot, string userId, int max, out int open)
    {
        lock (_Lock)
        {
            open = _PerUser.GetValueOrDefault(userId);
            if (open >= max || _Slots.ContainsKey(slot))
                return false;
            _Slots[slot] = userId;
            _PerUser[userId] = open + 1;
            return true;
        }
    }

    /// <summary>Releases the slot (only once: a second call does nothing and returns false).</summary>
    public bool Release(string slot)
    {
        lock (_Lock)
        {
            if (!_Slots.Remove(slot, out var userId))
                return false;
            if (_PerUser.GetValueOrDefault(userId) <= 1)
                _PerUser.Remove(userId);
            else
                _PerUser[userId]--;
            return true;
        }
    }

    /// <summary>
    ///     Runs <paramref name="onDue" /> in <paramref name="dueIn" />, unless the session is connected before (<see cref="Disarm" />).
    /// </summary>
    public void Arm(string sessionId, TimeSpan dueIn, Func<Task> onDue)
    {
        var timer = time.CreateTimer(_ =>
        {
            if (Disarm(sessionId))
                _ = onDue();
        }, null, dueIn < TimeSpan.Zero ? TimeSpan.Zero : dueIn, Timeout.InfiniteTimeSpan);
        lock (_Lock)
        {
            if (_Deadlines.Remove(sessionId, out var previous))
                previous.Dispose();
            _Deadlines[sessionId] = timer;
        }
    }

    /// <summary>Removes the deadline (session connected or closed); true if it was still there.</summary>
    public bool Disarm(string sessionId)
    {
        ITimer? timer;
        lock (_Lock)
        {
            if (!_Deadlines.Remove(sessionId, out timer))
                return false;
        }

        timer.Dispose();
        return true;
    }
}
