namespace Wilco.Api.Tests.Support;

/// <summary>Test clock: each wait ends immediately, and the time advances by its duration.</summary>
internal sealed class InstantTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _Now = start;

    public override DateTimeOffset GetUtcNow() => _Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _Now += dueTime;
        callback(state);
        return new DoneTimer();
    }

    private sealed class DoneTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
