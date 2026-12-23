using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Disc of the live CPU and RAM tiles: empty at opening, filled only with the measurements received since, adjustable number from 10 to 60.</summary>
[TestFixture]
public sealed class UsageTileDiscTests
{
    private static readonly DateTimeOffset _Opened = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private static List<RecentSample> At(int first, int count) =>
        [.. Enumerable.Range(first, count).Select(i => new RecentSample(i / 100.0, _Opened.AddSeconds(i)))];

    [Test]
    public void SinceOpened_WhenNoPoint_ShouldGiveAnEmptyDiscWithoutError()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UsageTileMath.SinceOpened(null, _Opened, 10), Is.Empty);
            Assert.That(UsageTileMath.SinceOpened([], _Opened, 10), Is.Empty);
        });
    }

    [Test]
    public void SinceOpened_WhenPointsBeforeOpening_ShouldExcludeThem()
    {
        var points = At(-30, 30);
        Assert.That(UsageTileMath.SinceOpened(points, _Opened, 10), Is.Empty, "l'historique du serveur ne remplit pas le rond");
    }

    [Test]
    public void SinceOpened_WhenPointsBeforeAndAfter_ShouldKeepOnlyTheOnesFromOpening()
    {
        var points = At(-5, 10);
        var shown = UsageTileMath.SinceOpened(points, _Opened, 10);
        Assert.Multiple(() =>
        {
            Assert.That(shown, Has.Count.EqualTo(5));
            Assert.That(shown[0].At, Is.EqualTo(_Opened), "une mesure à l'instant de l'ouverture compte");
        });
    }

    [Test]
    public void SinceOpened_WhenMoreThanTheCount_ShouldKeepTheLatestOnes()
    {
        var shown = UsageTileMath.SinceOpened(At(0, 25), _Opened, 12);
        Assert.Multiple(() =>
        {
            Assert.That(shown, Has.Count.EqualTo(12));
            Assert.That(shown[^1].At, Is.EqualTo(_Opened.AddSeconds(24)));
            Assert.That(shown[0].At, Is.EqualTo(_Opened.AddSeconds(13)));
        });
    }

    [Test]
    public void Accumulate_WhenThePageRepassesTheLastTenEachTime_ShouldGrowPastTenWithoutDuplicates()
    {
        IReadOnlyList<RecentSample> seen = [];
        for (var now = 1; now <= 40; now++)
        {
            var lastTen = At(0, now + 1).TakeLast(10).ToList();
            seen = UsageTileMath.Accumulate(seen, lastTen, _Opened, 30);
        }

        Assert.Multiple(() =>
        {
            Assert.That(seen, Has.Count.EqualTo(30));
            Assert.That(seen.Select(s => s.At).Distinct().Count(), Is.EqualTo(30));
            Assert.That(seen[^1].At, Is.EqualTo(_Opened.AddSeconds(40)));
        });
    }

    [Test]
    public void Accumulate_WhenTheFirstRenderCarriesTheServerHistory_ShouldStayEmptyUntilNewMeasures()
    {
        var history = At(-60, 60);
        var seen = UsageTileMath.Accumulate([], history, _Opened, 10);
        Assert.That(seen, Is.Empty);
        seen = UsageTileMath.Accumulate(seen, [.. history.TakeLast(9), .. At(0, 2)], _Opened, 10);
        Assert.That(seen.Select(s => s.At), Is.EqualTo(new[] { _Opened, _Opened.AddSeconds(1) }));
    }

    [TestCase(0L, 10)]
    [TestCase(10L, 10)]
    [TestCase(25L, 25)]
    [TestCase(60L, 60)]
    [TestCase(500L, 60)]
    public void DiscCount_WhenSettingGiven_ShouldStayBetweenTenAndSixty(long setting, int expected) =>
        Assert.That(UsageTileMath.DiscCount(setting), Is.EqualTo(expected));

    [Test]
    public void DirectSettings_ShouldGiveTheRhythmOfOneSecondAndTheDiscMeasures()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DirectSettings.RhythmSeconds.Default, Is.EqualTo("1"));
            Assert.That((DirectSettings.RhythmSeconds.Min, DirectSettings.RhythmSeconds.Max), Is.EqualTo((1.0, 3600.0)));
            Assert.That(DirectSettings.DiscMeasures.Key, Is.EqualTo("interface.direct.mesures-rond"));
            Assert.That(DirectSettings.DiscMeasures.Group, Is.EqualTo(SettingGroups.Interface));
            Assert.That(DirectSettings.DiscMeasures.Default, Is.EqualTo("10"));
            Assert.That((DirectSettings.DiscMeasures.Min, DirectSettings.DiscMeasures.Max), Is.EqualTo((10.0, 60.0)));
            Assert.That(DirectSettings.DiscMeasures.Order, Is.EqualTo(DirectSettings.RhythmSeconds.Order + 1), "juste après le rythme");
            Assert.That(SettingsCatalog.All.Select(d => d.Key), Does.Contain(DirectSettings.DiscMeasures.Key));
            Assert.That(UsageTileMath.DiscRecentCount, Is.EqualTo(10), "le plancher reste dix");
        });
    }

    [Test]
    public void Wait_WhenReadFasterOrSlowerThanTheRhythm_ShouldNeverPileUpReads()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LiveRhythm.Wait(1, TimeSpan.FromMilliseconds(300)), Is.EqualTo(TimeSpan.FromMilliseconds(700)), "le relevé tombe à chaque seconde");
            Assert.That(LiveRhythm.Wait(1, TimeSpan.FromSeconds(3)), Is.EqualTo(TimeSpan.FromMilliseconds(250)), "lecture plus longue : la suivante attend la fin de celle-ci, un court répit");
            Assert.That(LiveRhythm.Wait(3600, TimeSpan.FromSeconds(1)), Is.EqualTo(TimeSpan.FromSeconds(3599)));
            Assert.That(LiveRhythm.Choices(1), Is.EqualTo(new[] { 1, 2, 3, 5, 10 }), "la personne peut garder 1 s");
        });
    }
}
