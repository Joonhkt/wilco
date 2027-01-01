using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Password checks sent together: only a few are computed at the same time, none is lost.</summary>
[TestFixture]
public sealed class PasswordHashGateTests
{
    [Test]
    public async Task RunAsync_WhenManyAreAskedTogether_ShouldComputeAFewAtATime()
    {
        var (running, highest) = (0, 0);

        var done = await Task.WhenAll(Enumerable.Range(0, PasswordHashGate.Slots * 4).Select(i => Task.Run(() => PasswordHashGate.RunAsync(() =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref highest, now);
            Thread.Sleep(20);
            Interlocked.Decrement(ref running);
            return i;
        }, CancellationToken.None))));

        Assert.Multiple(() =>
        {
            Assert.That(highest, Is.LessThanOrEqualTo(PasswordHashGate.Slots));
            Assert.That(done, Is.EqualTo(Enumerable.Range(0, done.Length)));
        });
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (var seen = Volatile.Read(ref target); value > seen; seen = Volatile.Read(ref target))
            if (Interlocked.CompareExchange(ref target, value, seen) == seen)
                return;
    }
}
