namespace Entities.Services;

/// <summary>
///     Deadline of a step wait (pure core, tested). Time spent waiting for a person's answer does not count: after their
///     answer, <see cref="Restart" /> gives a full delay again, so that a step never fails because the answer came late.
/// </summary>
public sealed class WaitDeadline(DateTimeOffset start, TimeSpan limit)
{
    /// <summary>Instant beyond which the wait fails.</summary>
    public DateTimeOffset At { get; private set; } = start + limit;

    /// <summary>A full delay from <paramref name="answeredAt" /> (the answer received).</summary>
    public void Restart(DateTimeOffset answeredAt) => At = answeredAt + limit;

    public bool IsExpired(DateTimeOffset now) => now >= At;
}
