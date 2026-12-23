using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Curves of the "Load" block of a node's page: peak, point interval, SVG paths.</summary>
[TestFixture]
public sealed class LoadChartTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Trim_WhenLastSlotsAreEmpty_ShouldDrawTheCurveOnTheWholeWidth", Trim_WhenLastSlotsAreEmpty_ShouldDrawTheCurveOnTheWholeWidth),
            ("DateTicks_ShouldSayTheRealDates", DateTicks_ShouldSayTheRealDates),
            ("Trim_WhenHistoryIsShorterThanThePeriod_ShouldKeepItsPlaceInsteadOfStretchingIt", Trim_WhenHistoryIsShorterThanThePeriod_ShouldKeepItsPlaceInsteadOfStretchingIt),
            ("Step_ShouldGiveTheMostFrequentGapBetweenPoints", Step_ShouldGiveTheMostFrequentGapBetweenPoints),
            ("Peak_ShouldGiveTheHighestValueAndItsRankIgnoringGaps", Peak_ShouldGiveTheHighestValueAndItsRankIgnoringGaps),
            ("Line_ShouldScaleOnTheTopAndCutAtMissingPoints", Line_ShouldScaleOnTheTopAndCutAtMissingPoints),
            ("Area_ShouldCloseEachSegmentOnTheAxis", Area_ShouldCloseEachSegmentOnTheAxis),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("hour", 1)""", () => Window_ShouldGiveTheLengthOfThePeriod("hour", 1)),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("day", 24)""", () => Window_ShouldGiveTheLengthOfThePeriod("day", 24)),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("week", 168)""", () => Window_ShouldGiveTheLengthOfThePeriod("week", 168)),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("month", 720)""", () => Window_ShouldGiveTheLengthOfThePeriod("month", 720)),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("year", 8760)""", () => Window_ShouldGiveTheLengthOfThePeriod("year", 8760)),
            ("""Window_ShouldGiveTheLengthOfThePeriod ("inconnu", 24)""", () => Window_ShouldGiveTheLengthOfThePeriod("inconnu", 24)),
            ("Line_WhenValueExceedsTheTop_ShouldStayInsideTheFrame", Line_WhenValueExceedsTheTop_ShouldStayInsideTheFrame),
            ("Line_WhenASinglePointStandsAlone_ShouldDrawATinyStroke", Line_WhenASinglePointStandsAlone_ShouldDrawATinyStroke),
            ("HitIndexes_WhenFewPoints_ShouldKeepEveryPoint", HitIndexes_WhenFewPoints_ShouldKeepEveryPoint),
            ("HitIndexes_WhenManyPoints_ShouldKeepAtMostMaxEvenlySpacedFromFirstToLast", HitIndexes_WhenManyPoints_ShouldKeepAtMostMaxEvenlySpacedFromFirstToLast),
            ("HitStyle_WhenEveryPointKept_ShouldGiveTheBandOfOneInterval", HitStyle_WhenEveryPointKept_ShouldGiveTheBandOfOneInterval),
            ("HitStyle_WhenPointsSkipped_ShouldCoverTheWholeWidthWithoutGap", HitStyle_WhenPointsSkipped_ShouldCoverTheWholeWidthWithoutGap),
            ("Positions_WhenHistoryIsShorterThanThePeriod_ShouldStartWhereTheDataStartsAndKeepGaps", Positions_WhenHistoryIsShorterThanThePeriod_ShouldStartWhereTheDataStartsAndKeepGaps),
            ("Line_WhenPositionsAreGiven_ShouldPlaceThePointsByTime", Line_WhenPositionsAreGiven_ShouldPlaceThePointsByTime),
            ("HitBands_WhenSeveralPointsShareAZone_ShouldShowThePeakOfTheZone", HitBands_WhenSeveralPointsShareAZone_ShouldShowThePeakOfTheZone),
            ("HitBands_WhenHistoryStartsLate_ShouldCoverOnlyTheDrawnPartWithoutGap", HitBands_WhenHistoryStartsLate_ShouldCoverOnlyTheDrawnPartWithoutGap),
            ("Y_ShouldPlaceTheValueFromTheBottom (0.05, 0.1, 64, 32)", () => Y_ShouldPlaceTheValueFromTheBottom(0.05, 0.1, 64, 32)),
            ("Y_ShouldPlaceTheValueFromTheBottom (0.8, 1, 64, 12.8)", () => Y_ShouldPlaceTheValueFromTheBottom(0.8, 1, 64, 12.8)),
            ("Y_ShouldPlaceTheValueFromTheBottom (0.5, 0, 64, 64)", () => Y_ShouldPlaceTheValueFromTheBottom(0.5, 0, 64, 64)));

        void Trim_WhenLastSlotsAreEmpty_ShouldDrawTheCurveOnTheWholeWidth()
        {
            var start = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
            // 35 days in 12 h slots (PBS, "month"): the last 3 without a value, the first 2 too.
            var points = Enumerable.Range(0, 70).Select(i => (Time: start.AddHours(12 * i), Value: i is < 2 or >= 67 ? (double?)null : i)).ToList();

            var trimmed = LoadChart.Trim(points, p => p.Time, p => p.Value is not null, TimeSpan.FromDays(30));

            Assert.Multiple(() =>
            {
                Assert.That(trimmed[^1].Value, Is.EqualTo(66), "fin : le dernier point rempli");
                Assert.That(trimmed[0].Time, Is.GreaterThanOrEqualTo(trimmed[^1].Time - TimeSpan.FromDays(30)), "30 jours depuis le dernier point rempli");
                Assert.That(trimmed, Has.Count.EqualTo(61));
                Assert.That(LoadChart.Trim(points.Select(p => p with { Value = null }).ToList(), p => p.Time, p => p.Value is not null, TimeSpan.FromDays(30)),
                    Is.Empty, "aucun point rempli");
            });
        }

        void DateTicks_ShouldSayTheRealDates()
        {
            var start = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
            var times = Enumerable.Range(0, 9).Select(i => start.AddHours(12 * i)).ToList();

            var ticks = LoadChart.DateTicks(times, "aujourd'hui");

            Assert.Multiple(() =>
            {
                Assert.That(ticks, Has.Length.EqualTo(3));
                Assert.That(ticks[0], Is.EqualTo(start.ToLocalTime().ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(ticks[1], Is.EqualTo(times[4].ToLocalTime().ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(ticks[2], Is.EqualTo("aujourd'hui"));
                Assert.That(LoadChart.DateTicks([], "aujourd'hui"), Is.EqualTo(new[] { "", "", "aujourd'hui" }));
            });
        }

        void Trim_WhenHistoryIsShorterThanThePeriod_ShouldKeepItsPlaceInsteadOfStretchingIt()
        {
            var start = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
            // Recent datastore: 4 days of values at the end of the 35 days.
            var points = Enumerable.Range(0, 70).Select(i => (Time: start.AddHours(12 * i), Value: i < 62 ? (double?)null : i)).ToList();

            var trimmed = LoadChart.Trim(points, p => p.Time, p => p.Value is not null, TimeSpan.FromDays(30));

            Assert.Multiple(() =>
            {
                Assert.That(trimmed, Has.Count.EqualTo(61), "toujours 30 jours sur l'axe");
                Assert.That(trimmed.Count(p => p.Value is not null), Is.EqualTo(8), "les 4 jours à droite, pas étirés");
                Assert.That(trimmed[0].Value, Is.Null);
            });
        }

        void Step_ShouldGiveTheMostFrequentGapBetweenPoints()
        {
            var start = new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);
            // 30 min interval, with a gap of an hour and a half.
            var times = new[] { 0, 30, 60, 150, 180 }.Select(m => start.AddMinutes(m)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(LoadChart.Step(times), Is.EqualTo(TimeSpan.FromMinutes(30)));
                Assert.That(LoadChart.Step([start]), Is.Null);
            });
        }

        void Peak_ShouldGiveTheHighestValueAndItsRankIgnoringGaps()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadChart.Peak([0.1, null, 0.47, 0.2]), Is.EqualTo((2, 0.47)));
                Assert.That(LoadChart.Peak([0.3, 0.3]), Is.EqualTo((0, 0.3)), "le premier des égaux");
                Assert.That(LoadChart.Peak([null, null]), Is.Null);
                Assert.That(LoadChart.Peak([]), Is.Null);
            });
        }

        void Line_ShouldScaleOnTheTopAndCutAtMissingPoints()
        {
            var path = LoadChart.Line([0, 0.5, null, 1, 0.25], 1, 200, 64);

            Assert.That(path, Is.EqualTo("M0 64 L50 32 M150 0 L200 48"));
        }

        void Area_ShouldCloseEachSegmentOnTheAxis()
        {
            var area = LoadChart.Area([0, 0.5, null, 1, 0.25], 1, 200, 64);

            Assert.That(area, Is.EqualTo("M0 64 L50 32 L50 64 L0 64 Z M150 0 L200 48 L200 64 L150 64 Z"));
        }

        void Positions_WhenHistoryIsShorterThanThePeriod_ShouldStartWhereTheDataStartsAndKeepGaps()
        {
            var end = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
            // 3 days of history over "30 d": points at days -3, -1 and 0 (day -2 is missing).
            var xs = LoadChart.Positions([end.AddDays(-3), end.AddDays(-1), end], TimeSpan.FromDays(30), 300);

            Assert.Multiple(() =>
            {
                Assert.That(xs[0], Is.EqualTo(270).Within(1e-9), "27 jours vides à gauche, la courbe ne s'étire pas");
                Assert.That(xs[1], Is.EqualTo(290).Within(1e-9), "le jour manquant reste un trou sur l'axe");
                Assert.That(xs[2], Is.EqualTo(300).Within(1e-9));
                Assert.That(LoadChart.Positions([], TimeSpan.FromDays(30), 300), Is.Empty);
            });
        }

        void Line_WhenPositionsAreGiven_ShouldPlaceThePointsByTime() =>
            Assert.That(LoadChart.Line([0, 1], 1, 200, 64, [150, 200]), Is.EqualTo("M150 64 L200 0"));

        void HitBands_WhenSeveralPointsShareAZone_ShouldShowThePeakOfTheZone()
        {
            // 12 points in 4 zones of 3: the peak of each zone, including that of the period (0.9 at rank 7), is the one the tooltip shows.
            double?[] values = [0.1, 0.2, 0.1, 0.1, 0.3, 0.2, 0.2, 0.9, 0.1, null, null, 0.4];
            var xs = Enumerable.Range(0, 12).Select(i => i * 10.0).ToArray();

            var bands = LoadChart.HitBands(values, xs, 110, 4);

            Assert.Multiple(() =>
            {
                Assert.That(bands.Select(b => (b.First, b.Last)), Is.EqualTo(new[] { (0, 2), (3, 5), (6, 8), (9, 11) }));
                Assert.That(bands.Select(b => b.Peak), Is.EqualTo(new int?[] { 1, 4, 7, 11 }));
                Assert.That(bands.Select(b => b.Peak), Does.Contain(LoadChart.Peak(values)!.Value.Index), "le pic annoncé a sa bulle");
                Assert.That(LoadChart.HitBands(values, xs, 110, 240).Select(b => b.Peak), Is.EqualTo(new int?[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, null, null, 11 }),
                    "moins de points que de zones : une zone par point");
            });
        }

        void HitBands_WhenHistoryStartsLate_ShouldCoverOnlyTheDrawnPartWithoutGap()
        {
            // 8 points between 130 and 200 on a width of 200: nothing to hover in the empty 65% on the left.
            var xs = Enumerable.Range(0, 8).Select(i => 130.0 + (i * 10)).ToArray();
            var values = Enumerable.Range(0, 8).Select(i => (double?)i).ToArray();

            var bands = LoadChart.HitBands(values, xs, 200, 3);
            var widths = bands.Select(b => double.Parse(b.Style.Split("width:")[1].Split('%')[0], System.Globalization.CultureInfo.InvariantCulture)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(bands[0].Style, Does.StartWith("left:65%"));
                Assert.That(widths.Sum(), Is.EqualTo(35).Within(0.01), "de 65 % à 100 %, sans trou ni chevauchement");
            });
        }

        void Window_ShouldGiveTheLengthOfThePeriod(string timeframe, int hours) =>
            Assert.That(LoadChart.Window(timeframe), Is.EqualTo(TimeSpan.FromHours(hours)));

        void Line_WhenValueExceedsTheTop_ShouldStayInsideTheFrame() =>
            Assert.That(LoadChart.Line([2, -1], 1, 100, 64), Is.EqualTo("M0 0 L100 64"));

        void Line_WhenASinglePointStandsAlone_ShouldDrawATinyStroke() =>
            Assert.That(LoadChart.Line([null, 0.5, null], 1, 200, 64), Is.EqualTo("M100 32 L100.5 32"));

        void Y_ShouldPlaceTheValueFromTheBottom(double value, double top, double height, double expected) =>
            Assert.That(LoadChart.Y(value, top, height), Is.EqualTo(expected).Within(1e-9));

        void HitIndexes_WhenFewPoints_ShouldKeepEveryPoint()
        {
            Assert.That(LoadChart.HitIndexes(5, 240), Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
            Assert.That(LoadChart.HitIndexes(0, 240), Is.Empty);
        }

        void HitIndexes_WhenManyPoints_ShouldKeepAtMostMaxEvenlySpacedFromFirstToLast()
        {
            var indexes = LoadChart.HitIndexes(1440, 240);

            Assert.That(indexes, Has.Length.EqualTo(240));
            Assert.That(indexes[0], Is.EqualTo(0));
            Assert.That(indexes[^1], Is.EqualTo(1439));
            Assert.That(indexes, Is.Ordered.Ascending.And.Unique);
        }

        void HitStyle_WhenEveryPointKept_ShouldGiveTheBandOfOneInterval()
        {
            var indexes = LoadChart.HitIndexes(5, 240);

            Assert.That(LoadChart.HitStyle(indexes, 0, 5), Is.EqualTo("left:0%;width:12.5%;--cursor:0%"));
            Assert.That(LoadChart.HitStyle(indexes, 2, 5), Is.EqualTo("left:37.5%;width:25%;--cursor:50%"));
            Assert.That(LoadChart.HitStyle(indexes, 4, 5), Is.EqualTo("left:87.5%;width:12.5%;--cursor:100%"));
        }

        void HitStyle_WhenPointsSkipped_ShouldCoverTheWholeWidthWithoutGap()
        {
            var indexes = LoadChart.HitIndexes(1440, 240);
            double covered = 0;
            for (var k = 0; k < indexes.Length; k++)
            {
                var style = LoadChart.HitStyle(indexes, k, 1440);
                var width = double.Parse(style.Split("width:")[1].Split('%')[0], System.Globalization.CultureInfo.InvariantCulture);
                covered += width;
            }

            Assert.That(covered, Is.EqualTo(100).Within(0.5));
        }
    }
}
