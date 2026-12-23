using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>ISO content kept per datacenter: a read started before an action does not return, at its end, a previous content.</summary>
[TestFixture]
public sealed class IsoServiceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1000);

    private static IReadOnlyList<IsoFileDto> Files(params string[] names) =>
        [.. names.Select(n => new IsoFileDto { Storage = "local", Node = "pve1", VolId = $"local:iso/{n}", Name = n })];

    [Test]
    public void Store_WhenAGestureForgotTheContentDuringTheRead_ShouldNotKeepTheStaleRead()
    {
        var cache = new IsoContentCache();
        var generation = cache.Generation("dc1");

        cache.Forget("dc1");
        cache.Store("dc1", "dc1|local@pve1", generation, Now, Files("old.iso"));

        Assert.That(cache.TryGet("dc1|local@pve1", Now, TimeSpan.FromSeconds(30), out _), Is.False);
    }

    [Test]
    public void Store_WhenNoGestureHappened_ShouldKeepTheReadUntilItExpires()
    {
        var cache = new IsoContentCache();
        cache.Store("dc1", "dc1|local@pve1", cache.Generation("dc1"), Now, Files("a.iso"));

        Assert.That(cache.TryGet("dc1|local@pve1", Now.AddSeconds(10), TimeSpan.FromSeconds(30), out var files), Is.True);
        Assert.That(files.Select(f => f.Name), Is.EqualTo(new[] { "a.iso" }));
        Assert.That(cache.TryGet("dc1|local@pve1", Now.AddSeconds(31), TimeSpan.FromSeconds(30), out _), Is.False);
    }

    [Test]
    public void Forget_ShouldDropOnlyTheKeysOfThatDatacenter()
    {
        var cache = new IsoContentCache();
        cache.Store("dc1", "dc1|x", cache.Generation("dc1"), Now, Files("a.iso"));
        cache.Store("dc10", "dc10|x", cache.Generation("dc10"), Now, Files("b.iso"));

        cache.Forget("dc1");

        Assert.That(cache.TryGet("dc1|x", Now, TimeSpan.FromSeconds(30), out _), Is.False);
        Assert.That(cache.TryGet("dc10|x", Now, TimeSpan.FromSeconds(30), out _), Is.True);
    }
}
