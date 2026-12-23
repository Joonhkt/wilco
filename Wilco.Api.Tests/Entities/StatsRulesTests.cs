using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Stats page of a host or VM: cards shown, min/avg/max, address, layout.</summary>
[TestFixture]
public sealed class StatsRulesTests
{
    [Test]
    public void HostCards_WhenNoPressure_ShouldHideTheThreePressureCards()
    {
        var cards = StatsRules.HostCards(false, false, false).Select(c => c.Metric);

        Assert.That(cards, Is.EqualTo(new[] { "cpu", "load", "ram", "swap", "root", "net" }));
    }

    [Test]
    public void HostCards_WhenAllPressures_ShouldPutEachUnderItsSection()
    {
        var cards = StatsRules.HostCards(true, true, true);

        Assert.Multiple(() =>
        {
            Assert.That(cards.Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "load", "cpu-pressure", "ram", "swap", "memory-pressure", "root", "io-pressure", "net" }));
            Assert.That(cards.Single(c => c.Metric == "io-pressure").Section, Is.EqualTo(StatsSection.Disk));
            Assert.That(StatsRules.Sections(cards), Is.EqualTo(new[] { StatsSection.Cpu, StatsSection.Memory, StatsSection.Disk, StatsSection.Network }));
        });
    }

    [Test]
    public void GuestCards_WhenPressureMissing_ShouldKeepCpuRamDiskAndNetwork()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.GuestCards(false).Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "ram", "disk", "net" }));
            Assert.That(StatsRules.GuestCards(true).Select(c => c.Metric), Is.EqualTo(new[] { "cpu", "cpu-pressure", "ram", "disk", "net" }));
        });
    }

    [Test]
    public void HasValues_WhenOnlyGaps_ShouldBeFalse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.HasValues([null, null, double.NaN]), Is.False);
            Assert.That(StatsRules.HasValues([null, 0d]), Is.True);
        });
    }

    [Test]
    public void Summary_WhenGapsInTheSeries_ShouldIgnoreThem()
    {
        var summary = StatsRules.Summary([0.2, null, 0.4, 0.9, null]);

        Assert.That(summary, Is.EqualTo(new StatsSummary(0.2, 0.5, 0.9)));
    }

    [Test]
    public void Summary_WhenNoValue_ShouldBeNull()
    {
        Assert.That(StatsRules.Summary([null]), Is.Null);
    }

    [TestCase(null, "day")]
    [TestCase("WEEK", "week")]
    [TestCase("year", "year")]
    [TestCase("decade", "day")]
    public void Timeframe_WhenReadFromTheAddress_ShouldFallBackOnDay(string? value, string expected)
    {
        Assert.That(StatsRules.Timeframe(value), Is.EqualTo(expected));
    }

    [Test]
    public void Metric_WhenTheCardIsNotShown_ShouldBeNull()
    {
        var cards = StatsRules.HostCards(false, false, false);

        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.Metric("RAM", cards), Is.EqualTo("ram"));
            Assert.That(StatsRules.Metric("cpu-pressure", cards), Is.Null);
            Assert.That(StatsRules.Metric(null, cards), Is.Null);
        });
    }

    [Test]
    public void Link_WhenMetricAndPeriodGiven_ShouldKeepThemInTheQuery()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.Link("/datacenters/a/nodes/pve1", "cpu", "week"), Is.EqualTo("/datacenters/a/nodes/pve1/stats?m=cpu&t=week"));
            Assert.That(StatsRules.Link("/datacenters/a/vms/100", "net", "day"), Is.EqualTo("/datacenters/a/vms/100/stats?m=net"));
            Assert.That(StatsRules.Link("/datacenters/a/vms/100"), Is.EqualTo("/datacenters/a/vms/100/stats"));
        });
    }

    [Test]
    public void Link_WhenSoloAsked_ShouldAddTheDedicatedPageFlagOnlyWithAMetric()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.Link("/datacenters/a/vms/100", "cpu", "week", solo: true), Is.EqualTo("/datacenters/a/vms/100/stats?m=cpu&t=week&seule=1"));
            Assert.That(StatsRules.Link("/datacenters/a/vms/100", "cpu", solo: true), Is.EqualTo("/datacenters/a/vms/100/stats?m=cpu&seule=1"));
            Assert.That(StatsRules.Link("/datacenters/a/vms/100", solo: true), Is.EqualTo("/datacenters/a/vms/100/stats"));
            Assert.That(AppLinks.GuestStats("a", 100, "net", "hour", true), Does.EndWith("/vms/100/stats?m=net&t=hour&seule=1"));
            // The link already adds "/stats": never "/stats/stats" (page not found).
            Assert.That(AppLinks.ClusterStats("a", "cpu", "hour", true), Does.EndWith("/a/stats?m=cpu&t=hour&seule=1").And.Not.Contain("/stats/stats"));
        });
    }

    [Test]
    public void SoloQuery_WhenAMetricIsOpen_ShouldKeepThePeriodAndDropTheBigView()
    {
        var solo = StatsRules.SoloQuery("cpu");
        var board = StatsRules.BoardQuery("cpu");

        Assert.Multiple(() =>
        {
            Assert.That(solo, Is.EquivalentTo(new Dictionary<string, object?> { ["m"] = "cpu", ["seule"] = "1", ["c"] = null, ["v"] = null }));
            Assert.That(solo.ContainsKey("t"), Is.False, "la période (« t ») n'est pas touchée : elle reste dans l'adresse");
            Assert.That(board, Is.EquivalentTo(new Dictionary<string, object?> { ["m"] = "cpu", ["seule"] = null, ["c"] = null, ["v"] = null }));
            Assert.That(StatsRules.IsSolo("1"), Is.True);
            Assert.That(StatsRules.IsSolo(null), Is.False);
            Assert.That(StatsRules.IsSolo("0"), Is.False);
        });
    }

    [Test]
    public void NearestIndex_WhenTimeFallsBetweenPoints_ShouldGiveTheClosestPointAndTheEarlierOnATie()
    {
        var t0 = new DateTimeOffset(2026, 11, 12, 8, 0, 0, TimeSpan.Zero);
        IReadOnlyList<DateTimeOffset> times = [t0, t0.AddMinutes(1), t0.AddMinutes(2), t0.AddMinutes(10)];

        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.NearestIndex(times, t0.AddMinutes(-5)), Is.EqualTo(0), "avant le premier");
            Assert.That(StatsRules.NearestIndex(times, t0.AddMinutes(30)), Is.EqualTo(3), "après le dernier");
            Assert.That(StatsRules.NearestIndex(times, t0.AddMinutes(1)), Is.EqualTo(1), "exact");
            Assert.That(StatsRules.NearestIndex(times, t0.AddSeconds(80)), Is.EqualTo(1), "plus près du suivant moins un");
            Assert.That(StatsRules.NearestIndex(times, t0.AddSeconds(100)), Is.EqualTo(2));
            Assert.That(StatsRules.NearestIndex(times, t0.AddMinutes(6)), Is.EqualTo(2), "à égale distance : le plus ancien");
            Assert.That(StatsRules.NearestIndex([], t0), Is.EqualTo(-1));
            Assert.That(StatsRules.NearestIndex([t0], t0.AddHours(3)), Is.EqualTo(0));
        });
    }

    [TestCase(0, 1)]
    [TestCase(0.94, 1)]
    [TestCase(4.23, 5)]
    [TestCase(13, 20)]
    [TestCase(59.5e6, 1e8)]
    public void NiceTop_WhenGivenAMaximum_ShouldRoundUpToOneTwoOrFive(double max, double expected)
    {
        Assert.That(StatsRules.NiceTop(max), Is.EqualTo(expected).Within(1e-9));
    }

    [TestCase(0, 1)]
    [TestCase(double.NaN, 1)]
    [TestCase(400, 500)]
    [TestCase(700, 1024)]
    [TestCase(1600, 2 * 1024d)]
    [TestCase(1.3e6, 2 * 1024d * 1024)]
    [TestCase(2.2e6, 5 * 1024d * 1024)]
    [TestCase(59.5e6, 100 * 1024d * 1024)]
    [TestCase(600e6, 1024d * 1024 * 1024)]
    public void NiceRateTop_WhenGivenARate_ShouldRoundUpInTheDisplayedUnit(double max, double expected)
    {
        Assert.That(StatsRules.NiceRateTop(max), Is.EqualTo(expected).Within(1e-6));
    }

    [Test]
    public void NiceRateTop_WhenTheAxisIsLabelled_ShouldShowRoundTopAndMiddle()
    {
        var top = StatsRules.NiceRateTop(1.3e6);

        Assert.Multiple(() =>
        {
            Assert.That(LiveFormat.Rate(top), Does.StartWith("2").And.Contain("0 Mo/s"));
            Assert.That(LiveFormat.Rate(top / 2), Does.StartWith("1").And.Contain("0 Mo/s"));
            Assert.That(LiveFormat.Rate(StatsRules.NiceTop(1.3e6)), Does.StartWith("1").And.Contain("9 Mo/s"), "l'ancienne échelle, décimale");
        });
    }

    [TestCase(600e3, "1 Mo/s", "0,5 Mo/s")]
    [TestCase(1.3e6, "2 Mo/s", "1 Mo/s")]
    [TestCase(18e6, "20 Mo/s", "10 Mo/s")]
    [TestCase(300e3, "500 Ko/s", "250 Ko/s")]
    [TestCase(600e6, "1 Go/s", "0,5 Go/s")]
    public void RateTick_WhenTheAxisIsLabelled_ShouldKeepTheUnitOfTheTop(double max, string top, string middle)
    {
        var scale = StatsRules.NiceRateTop(max);
        string Shown(double value) => LiveFormat.RateTick(value, scale).Replace('.', ',').Replace('\u00a0', ' ');

        Assert.Multiple(() =>
        {
            Assert.That(Shown(scale), Is.EqualTo(top));
            Assert.That(Shown(scale / 2), Is.EqualTo(middle), "jamais « 512,0 Ko/s » sous « 1,0 Mo/s »");
            Assert.That(LiveFormat.RateTick(0, scale), Is.EqualTo(LiveFormat.Rate(0)));
            Assert.That(LiveFormat.RateTick(250, 500), Is.EqualTo(LiveFormat.Rate(250)), "sous 1 Ko/s : en octets");
        });
    }

    [TestCase(null, StatsLayout.Full)]
    [TestCase("split", StatsLayout.SideBySide)]
    [TestCase("panel", StatsLayout.Panel)]
    [TestCase("other", StatsLayout.Full)]
    public void Layout_WhenReadFromTheBrowser_ShouldRoundTrip(string? preference, StatsLayout expected)
    {
        var layout = StatsRules.Layout(preference);

        Assert.Multiple(() =>
        {
            Assert.That(layout, Is.EqualTo(expected));
            Assert.That(StatsRules.Layout(StatsRules.Preference(layout)), Is.EqualTo(layout));
        });
    }

    [TestCase("io", "cpu")]
    [TestCase("cpu", "cpu")]
    [TestCase("ram", "ram")]
    [TestCase("swap", "swap")]
    [TestCase("root", "root")]
    [TestCase("network", "net")]
    [TestCase("disk", "disk")]
    public void TileMetric_WhenTileClicked_ShouldOpenItsStatsCard(string tile, string expected) =>
        Assert.That(StatsRules.TileMetric(tile), Is.EqualTo(expected));

    [TestCase(true, false, true, StatsTileOpening.Slide)]
    [TestCase(true, false, false, StatsTileOpening.Slide)]
    [TestCase(true, true, true, StatsTileOpening.Page)]
    [TestCase(false, false, true, StatsTileOpening.Page)]
    [TestCase(false, true, false, StatsTileOpening.Nothing)]
    public void TileOpening_WhenSlideOrSplitView_ShouldPickSlideOrPage(bool hasSlide, bool embedded, bool hasPage, StatsTileOpening expected) =>
        Assert.That(StatsRules.TileOpening(hasSlide, embedded, hasPage), Is.EqualTo(expected));

    [Test]
    public void MergeOnTime_WhenNodesShareSteps_ShouldAlignValuesAndLeaveHoles()
    {
        var t0 = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        IReadOnlyList<(DateTimeOffset, double?)> a = [(t0, 0.1), (t0.AddMinutes(1), 0.2), (t0.AddMinutes(2), 0.3)];
        IReadOnlyList<(DateTimeOffset, double?)> b = [(t0.AddMinutes(1).AddSeconds(3), 0.5), (t0.AddMinutes(2).AddSeconds(3), null)];

        var (times, values) = StatsRules.MergeOnTime([a, b], TimeSpan.FromMinutes(1));

        Assert.Multiple(() =>
        {
            Assert.That(times, Is.EqualTo(new[] { t0, t0.AddMinutes(1), t0.AddMinutes(2) }));
            Assert.That(values[0], Is.EqualTo(new double?[] { 0.1, 0.2, 0.3 }));
            Assert.That(values[1], Is.EqualTo(new double?[] { null, 0.5, null }));
        });
    }

    [Test]
    public void MergeOnTime_WhenNoSeries_ShouldBeEmpty()
    {
        var (times, values) = StatsRules.MergeOnTime([]);

        Assert.That(times.Count + values.Count, Is.Zero);
    }

    [Test]
    public void AxisTicks_When24Hours_ShouldSayTheDayOnEveryTick()
    {
        var end = new DateTimeOffset(2026, 11, 9, 9, 28, 0, TimeSpan.Zero);
        var times = new[] { end.AddHours(-24), end.AddHours(-12), end };

        var ticks = StatsRules.AxisTicks(times, "day", "maintenant");

        Assert.Multiple(() =>
        {
            Assert.That(ticks[0], Does.Match(@"^\p{L}+\.? \d\d:\d\d$"));
            Assert.That(ticks[1], Does.Match(@"^\p{L}+\.? \d\d:\d\d$"));
            Assert.That(ticks[0], Is.Not.EqualTo(ticks[1]));
            Assert.That(ticks[2], Is.EqualTo("maintenant"));
        });
    }

    [Test]
    public void AxisTicks_WhenOneHour_ShouldShowTimesOnly()
    {
        var end = new DateTimeOffset(2026, 11, 9, 9, 28, 0, TimeSpan.Zero);

        var ticks = StatsRules.AxisTicks([end.AddHours(-1), end], "hour", "maintenant");

        Assert.That(ticks[0], Does.Match(@"^\d\d:\d\d$"));
    }

    [Test]
    public void AxisTicks_WhenAWeek_ShouldShowDayAndMonth()
    {
        var end = new DateTimeOffset(2026, 11, 9, 9, 28, 0, TimeSpan.Zero);

        var ticks = StatsRules.AxisTicks([end.AddDays(-7), end], "week", "maintenant");

        Assert.That(ticks[0], Does.Match(@"^\d\d/\d\d$"));
    }

    [Test]
    public void AxisTicks_WhenAYear_ShouldShowTheYearOnEveryTick()
    {
        var end = new DateTimeOffset(2026, 11, 9, 9, 28, 0, TimeSpan.Zero);

        var ticks = StatsRules.AxisTicks([end.AddDays(-365), end], "year", "maintenant");

        Assert.Multiple(() =>
        {
            Assert.That(ticks[0], Does.Match(@"^\d\d/\d\d/\d\d$"));
            Assert.That(ticks[1], Does.Match(@"^\d\d/\d\d/\d\d$"));
            Assert.That(ticks[0], Is.Not.EqualTo(ticks[1]));
        });
    }

    [Test]
    public void AxisTicks_WhenFewerThanTwoPoints_ShouldKeepOnlyTheLastLabel()
    {
        Assert.That(StatsRules.AxisTicks([], "day", "maintenant"), Is.EqualTo(new[] { "", "", "maintenant" }));
    }

    [Test]
    public void Headline_WhenTileIsAWholePercent_ShouldRoundLikeTheTile()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.Headline("cpu", 0.007), Does.StartWith("1").And.Not.Contain(","));
            Assert.That(StatsRules.Headline("io", 0.061), Does.StartWith("6").And.Contain(","));
        });
    }

    [Test]
    public void LeadSeries_WhenIoTile_ShouldPutIoWaitFirstOnTheCpuCard()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.LeadSeries("io"), Is.EqualTo(1));
            Assert.That(StatsRules.LeadSeries("cpu"), Is.Zero);
            Assert.That(StatsRules.TileMetric("io"), Is.EqualTo("cpu"));
            Assert.That(StatsRules.TileMetric("iops"), Is.EqualTo("io-pressure"));
        });
    }

    [Test]
    public void CardFor_WhenNoIoPressure_ShouldFallBackToTheSystemDiskNeverToAnotherMeasure()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.CardFor("io-pressure", ["cpu", "root"]), Is.EqualTo("root"));
            Assert.That(StatsRules.CardFor("io-pressure", ["cpu", "io-pressure", "root"]), Is.EqualTo("io-pressure"));
            Assert.That(StatsRules.CardFor("swap", ["cpu"]), Is.Null);
        });
    }

    [Test]
    public void BigCard_WhenSideBySideWithoutCard_ShouldPickTheHighlightedThenTheFirst()
    {
        var cards = StatsRules.HostCards(false, false, false);

        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.BigCard(null, "ram", StatsLayout.SideBySide, cards), Is.EqualTo("ram"));
            Assert.That(StatsRules.BigCard(null, null, StatsLayout.SideBySide, cards), Is.EqualTo("cpu"));
            Assert.That(StatsRules.BigCard(null, "ram", StatsLayout.Full, cards), Is.Null);
            Assert.That(StatsRules.BigCard("net", "ram", StatsLayout.Full, cards), Is.EqualTo("net"));
            Assert.That(StatsRules.BigCard("nope", null, StatsLayout.Panel, cards), Is.Null);
        });
    }

    [Test]
    public void BigQuery_WhenCardOpen_ShouldCarryCardAndLayoutAndNothingOtherwise()
    {
        var open = StatsRules.BigQuery("cpu", StatsLayout.SideBySide);
        var closed = StatsRules.BigQuery(null, StatsLayout.SideBySide);

        Assert.Multiple(() =>
        {
            Assert.That(open["c"], Is.EqualTo("cpu"));
            Assert.That(open["v"], Is.EqualTo("split"));
            Assert.That(closed["c"], Is.Null);
            Assert.That(closed["v"], Is.Null);
            Assert.That(StatsRules.LayoutFromQuery("panel"), Is.EqualTo(StatsLayout.Panel));
            Assert.That(StatsRules.LayoutFromQuery("x"), Is.Null);
        });
    }
}
