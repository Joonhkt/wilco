using System.Diagnostics;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Accelerated clock: time passes <paramref name="factor" /> times faster, timers included (Task.Delay with this clock).
///     Used for long waits (maximum wait for a person) without a clock driven step by step.
/// </summary>
internal sealed class AcceleratedTimeProvider(double factor) : TimeProvider
{
    private readonly DateTimeOffset _Start = DateTimeOffset.UtcNow;
    private readonly Stopwatch _Elapsed = Stopwatch.StartNew();

    public override DateTimeOffset GetUtcNow() => _Start + _Elapsed.Elapsed * factor;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, Scale(dueTime), Scale(period));

    private TimeSpan Scale(TimeSpan value) => value == Timeout.InfiniteTimeSpan || value <= TimeSpan.Zero ? value : value / factor;
}
