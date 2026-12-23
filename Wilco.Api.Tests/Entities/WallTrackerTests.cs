using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Memory of a wall between two readings ("since", trend, "New") and readable duration, pure core.</summary>
[TestFixture]
public sealed class WallTrackerTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(("Observe_WhenReadsFollowOrRepeat_ShouldKeepFirstSeenTrendAndNewOnce", Observe_WhenReadsFollowOrRepeat_ShouldKeepFirstSeenTrendAndNewOnce));

        void Observe_WhenReadsFollowOrRepeat_ShouldKeepFirstSeenTrendAndNewOnce()
        {
            var tracker = new WallTracker();
            IReadOnlyDictionary<string, WallTrack> Read(int seconds, params (string Key, int Score)[] items) =>
                tracker.Observe("w", items.ToDictionary(i => i.Key, i => i.Score), _Now.AddSeconds(seconds), newSeconds: 60, minGapSeconds: 15);
            var first = Read(0, ("a", 90));
            var second = Read(30, ("a", 95), ("b", 85));
            var twin = Read(31, ("a", 50), ("b", 85));
            var later = Read(120, ("b", 85));
            var back = Read(150, ("a", 91), ("b", 85));
            Assert.Multiple(() =>
            {
                Assert.That(first["a"].IsNew, Is.False, "première lecture : tout n'est pas « Nouveau »");
                Assert.That((second["a"].Trend, second["b"].IsNew), Is.EqualTo((WallTrend.Up, true)));
                Assert.That(twin["a"].Trend, Is.EqualTo(WallTrend.Up), "une seconde télé trop proche ne compte pas");
                Assert.That(later["b"].IsNew, Is.False, "« Nouveau » dure soixante secondes");
                Assert.That(later.ContainsKey("a"), Is.False, "sortie du défaut : oubliée");
                Assert.That(back["a"].Since, Is.EqualTo(_Now.AddSeconds(150)), "revenue en défaut : « depuis » repart");
                Assert.That(back["a"].IsNew, Is.True);
                Assert.That(WallTracker.Duration(47), Is.EqualTo("47 min"));
                Assert.That(WallTracker.Duration(62), Is.EqualTo("1 h 02"));
                Assert.That(WallTracker.Duration(200), Is.EqualTo("3 h 20"));
                Assert.That(WallTracker.Minutes(_Now, _Now.AddMinutes(-3)), Is.Zero);
            });
        }
    }
}
