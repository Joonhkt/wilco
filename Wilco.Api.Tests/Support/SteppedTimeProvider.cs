namespace Wilco.Api.Tests.Support;

/// <summary>Clock driven by the test, timers included: they end when the test advances past them.</summary>
internal sealed class SteppedTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly Lock _Lock = new();
    private readonly List<Timer> _Timers = [];
    private DateTimeOffset _Now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_Lock)
            return _Now;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        lock (_Lock)
            _Timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        List<Timer> due;
        lock (_Lock)
        {
            _Now += by;
            due = [.. _Timers.Where(t => t.Due <= _Now)];
            due.ForEach(t => t.Due = null);
        }

        due.ForEach(t => t.Callback(t.State));
    }

    // One shot: a period is not needed here.
    private sealed class Timer(SteppedTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        public DateTimeOffset? Due { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._Lock)
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._Now + dueTime;
            return true;
        }

        public void Dispose()
        {
            lock (clock._Lock)
                clock._Timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
