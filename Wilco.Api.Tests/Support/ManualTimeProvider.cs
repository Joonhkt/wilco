namespace Wilco.Api.Tests.Support;

/// <summary>Clock driven by the test.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _Now = start;

    public override DateTimeOffset GetUtcNow() => _Now;

    public void Advance(TimeSpan delta) => _Now += delta;
}
