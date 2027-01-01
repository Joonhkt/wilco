using Wilco.Api.Services.Prefetch;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Snapshot of a report's views: an action on a datacenter also empties the read already in flight.</summary>
[TestFixture]
public sealed class ViewSnapshotTests
{
    [Test]
    public async Task GetAsync_WhenRefreshIsAskedTwiceAtOnce_ShouldReadOnce()
    {
        var snapshot = new ViewSnapshot<string>(new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero)));
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        Task<string> Refresh() => snapshot.GetAsync("dc1", "month", _ =>
        {
            Interlocked.Increment(ref reads);
            return gate.Task;
        }, TimeSpan.FromMinutes(5), true, CancellationToken.None);

        var both = Task.WhenAll(Refresh(), Refresh());
        gate.SetResult("relue");
        await both;

        Assert.That(reads, Is.EqualTo(1));
    }

    [Test]
    public async Task Forget_WhenReadInFlight_ShouldNotStoreStaleEntry()
    {
        var snapshot = new ViewSnapshot<string>(new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero)));
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var age = TimeSpan.FromMinutes(5);

        var stale = snapshot.GetAsync("dc1", "month", _ => gate.Task, age, false, CancellationToken.None);
        snapshot.Forget("dc1");
        var fresh = await snapshot.GetAsync("dc1", "month", _ => Task.FromResult("après le geste"), age, false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        gate.SetResult("avant le geste");
        await stale;
        var kept = await snapshot.GetAsync("dc1", "month", _ => Task.FromResult("relue"), age, false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(fresh, Is.EqualTo("après le geste"), "la vue ne rejoint pas la lecture d'avant le geste");
            Assert.That(kept, Is.EqualTo("après le geste"), "la lecture d'avant le geste n'écrase pas l'instantané");
        });
    }

    [Test]
    public async Task Forget_WhenReadInFlightAndNoOtherRead_ShouldLeaveNothingStored()
    {
        var snapshot = new ViewSnapshot<string>(new ManualTimeProvider(new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero)));
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var stale = snapshot.GetAsync("dc1", "month", _ => gate.Task, TimeSpan.FromMinutes(5), false, CancellationToken.None);
        snapshot.Forget("dc1");
        gate.SetResult("avant le geste");
        await stale;

        Assert.That(snapshot.Count, Is.Zero, "rien n'est gardé : la prochaine ouverture relit et attend");
    }
}
