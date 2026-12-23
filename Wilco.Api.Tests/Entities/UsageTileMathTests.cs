using System.Globalization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class UsageTileMathTests
{
    private static readonly DateTimeOffset _End = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo _French = CultureInfo.GetCultureInfo("fr-FR");

    private static List<LivePoint> Series(int count, double step, Func<int, double?> value) =>
        Enumerable.Range(0, count).Select(i => new LivePoint(_End - TimeSpan.FromSeconds((count - 1 - i) * step), value(i))).ToList();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Text_WhenEnglish_ShouldTranslateTheUnitAndGlueThePercentSign", Text_WhenEnglish_ShouldTranslateTheUnitAndGlueThePercentSign),
            ("ArcPath_WhenCulturePrefersComma_ShouldStillWriteDecimalPoint", ArcPath_WhenCulturePrefersComma_ShouldStillWriteDecimalPoint),
            ("Average_WhenWindowFullyCovered_ShouldAverageAndKeepWindowMinutes", Average_WhenWindowFullyCovered_ShouldAverageAndKeepWindowMinutes),
            ("RecentPoints_WhenGapsAndMoreThanCount_ShouldKeepValueAndTimeOfTheLastOnes", RecentPoints_WhenGapsAndMoreThanCount_ShouldKeepValueAndTimeOfTheLastOnes),
            ("PeakWhen_WhenTodayYesterdayOrOlder_ShouldSayTimeWithTheRightDay", PeakWhen_WhenTodayYesterdayOrOlder_ShouldSayTimeWithTheRightDay),
            ("PeakLabelSize_WhenLongerText_ShouldGrowAndKeepThreeLines", PeakLabelSize_WhenLongerText_ShouldGrowAndKeepThreeLines),
            ("AgeSeconds_WhenAgainstLatest_ShouldRoundToSecondAndNeverGoNegative", AgeSeconds_WhenAgainstLatest_ShouldRoundToSecondAndNeverGoNegative),
            ("HitBands_WhenTenPoints_ShouldCutHalfWayAndReachTheEdges", HitBands_WhenTenPoints_ShouldCutHalfWayAndReachTheEdges),
            ("LabelOrigin_WhenNearRightEdgeOrTop_ShouldStayInsideTheSquare", LabelOrigin_WhenNearRightEdgeOrTop_ShouldStayInsideTheSquare),
            ("Spread_WhenFivePoints_ShouldCoverWidthAndInvertAxis", Spread_WhenFivePoints_ShouldCoverWidthAndInvertAxis),
            ("ClampInDisc_WhenPointOutsideDisc_ShouldLandOnTheCircleTowardsIt", ClampInDisc_WhenPointOutsideDisc_ShouldLandOnTheCircleTowardsIt),
            ("Average_WhenOnlyTwoMinutesReceived_ShouldReportRealDuration", Average_WhenOnlyTwoMinutesReceived_ShouldReportRealDuration),
            ("Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped (70.0, 90.0, 0.7, 0.9)", () => Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped(70.0, 90.0, 0.7, 0.9)),
            ("Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped (50.0, 80.0, 0.5, 0.8)", () => Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped(50.0, 80.0, 0.5, 0.8)),
            ("Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped (90.0, 70.0, 0.9, 0.9)", () => Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped(90.0, 70.0, 0.9, 0.9)),
            ("Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped (-5.0, 150.0, 0.0, 1.0)", () => Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped(-5.0, 150.0, 0.0, 1.0)),
            ("Polar_WhenQuarter_ShouldBeRightOfCentre", Polar_WhenQuarter_ShouldBeRightOfCentre),
            ("Display_WhenRam_ShouldBeGigabytesWithCommaAndOneDecimal", Display_WhenRam_ShouldBeGigabytesWithCommaAndOneDecimal),
            ("Average_WhenPointsOlderThanWindow_ShouldIgnoreThem", Average_WhenPointsOlderThanWindow_ShouldIgnoreThem),
            ("AreaPath_WhenFivePoints_ShouldCloseAtBottomAndHoldNoComma", AreaPath_WhenFivePoints_ShouldCloseAtBottomAndHoldNoComma),
            ("PeakHasArc_WhenGapUnderFourDegrees_ShouldBeFalse", PeakHasArc_WhenGapUnderFourDegrees_ShouldBeFalse),
            ("Normalize_WhenUnknownOrMissing_ShouldReturnNull", Normalize_WhenUnknownOrMissing_ShouldReturnNull),
            ("Recent_WhenMoreThanFive_ShouldKeepLastFiveInOrderWithoutGaps", Recent_WhenMoreThanFive_ShouldKeepLastFiveInOrderWithoutGaps),
            ("ArcPath_WhenMoreThanHalf_ShouldSetLargeArcFlagAndUseInvariantDecimals", ArcPath_WhenMoreThanHalf_ShouldSetLargeArcFlagAndUseInvariantDecimals),
            ("Average_WhenOnlyGaps_ShouldReturnNull", Average_WhenOnlyGaps_ShouldReturnNull),
            ("Average_WhenSingleFreshPoint_ShouldReportOneMinute", Average_WhenSingleFreshPoint_ShouldReportOneMinute),
            ("""Tone_WhenDefaultThresholds_ShouldPickState (0.37, "ok")""", () => Tone_WhenDefaultThresholds_ShouldPickState(0.37, "ok")),
            ("""Tone_WhenDefaultThresholds_ShouldPickState (0.70, "warn")""", () => Tone_WhenDefaultThresholds_ShouldPickState(0.70, "warn")),
            ("""Tone_WhenDefaultThresholds_ShouldPickState (0.89, "warn")""", () => Tone_WhenDefaultThresholds_ShouldPickState(0.89, "warn")),
            ("""Tone_WhenDefaultThresholds_ShouldPickState (0.90, "crit")""", () => Tone_WhenDefaultThresholds_ShouldPickState(0.90, "crit")),
            ("Degrees_WhenFractionGiven_ShouldMapToCircle (0.0, 0.0)", () => Degrees_WhenFractionGiven_ShouldMapToCircle(0.0, 0.0)),
            ("Degrees_WhenFractionGiven_ShouldMapToCircle (0.25, 90.0)", () => Degrees_WhenFractionGiven_ShouldMapToCircle(0.25, 90.0)),
            ("Degrees_WhenFractionGiven_ShouldMapToCircle (0.5, 180.0)", () => Degrees_WhenFractionGiven_ShouldMapToCircle(0.5, 180.0)),
            ("Degrees_WhenFractionGiven_ShouldMapToCircle (1.5, 360.0)", () => Degrees_WhenFractionGiven_ShouldMapToCircle(1.5, 360.0)),
            ("Display_WhenCpu_ShouldBeWholePercent", Display_WhenCpu_ShouldBeWholePercent),
            ("Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault (1, UsageTileStyle.Disc)", () => Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault(1, UsageTileStyle.Disc)),
            ("Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault (4, UsageTileStyle.Bars)", () => Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault(4, UsageTileStyle.Bars)),
            ("Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault (0, UsageTileStyle.Disc)", () => Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault(0, UsageTileStyle.Disc)),
            ("Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault (9, UsageTileStyle.Disc)", () => Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault(9, UsageTileStyle.Disc)),
            ("All_ShouldListFourStylesInBoardOrder", All_ShouldListFourStylesInBoardOrder),
            ("Recent_WhenValueAboveOne_ShouldClamp", Recent_WhenValueAboveOne_ShouldClamp),
            ("Smooth_WhenNoPoint_ShouldBeEmpty", Smooth_WhenNoPoint_ShouldBeEmpty));

        void Text_WhenEnglish_ShouldTranslateTheUnitAndGlueThePercentSign()
        {
            const long sixteenGigabytes = 16L * 1024 * 1024 * 1024;
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = new CultureInfo("en");
            try
            {
                Assert.Multiple(() =>
                {
                    Assert.That(UsageTileMath.Display(0.76, sixteenGigabytes, CultureInfo.InvariantCulture).Unit, Is.EqualTo("GB"));
                    Assert.That(UsageTileMath.Text(0.374, null, CultureInfo.InvariantCulture), Is.EqualTo("37%"));
                });
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }
        }

        void ArcPath_WhenCulturePrefersComma_ShouldStillWriteDecimalPoint()
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = _French;
            try
            {
                Assert.That(UsageTileMath.ArcPath(52, 47, 0.1, 0.3), Does.Match(@"^M[\d.]+,[\d.]+ A47,47 0 0 1 [\d.]+,[\d.]+$"));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        void Average_WhenWindowFullyCovered_ShouldAverageAndKeepWindowMinutes()
        {
            var points = Series(40, 10, i => i % 2 == 0 ? 0.2 : 0.4);
            var average = UsageTileMath.Average(points, _End, TimeSpan.FromMinutes(5));
            Assert.That(average, Is.Not.Null);
            Assert.That(average!.Value.Value, Is.EqualTo(0.3).Within(1e-9));
            Assert.That(average.Value.Minutes, Is.EqualTo(5));
        }

        void ClampInDisc_WhenPointOutsideDisc_ShouldLandOnTheCircleTowardsIt()
        {
            var inside = UsageTileMath.ClampInDisc(60, 52, 52, 31.5);
            var outside = UsageTileMath.ClampInDisc(82.4, 90, 52, 31.5);
            Assert.Multiple(() =>
            {
                Assert.That(inside, Is.EqualTo((60.0, 52.0)), "déjà dedans : inchangé");
                Assert.That(Math.Sqrt(Math.Pow(outside.X - 52, 2) + Math.Pow(outside.Y - 52, 2)), Is.EqualTo(31.5).Within(1e-9));
                Assert.That(outside.X, Is.GreaterThan(52));
                Assert.That(outside.Y, Is.GreaterThan(52));
            });
        }

        void Spread_WhenFivePoints_ShouldCoverWidthAndInvertAxis()
        {
            var pts = UsageTileMath.Spread([0, 0.5, 1, 0.5, 0], 10, 80, 0, 100);
            Assert.That(pts[0], Is.EqualTo((10.0, 100.0)));
            Assert.That(pts[2], Is.EqualTo((50.0, 0.0)));
            Assert.That(pts[4], Is.EqualTo((90.0, 100.0)));
        }

        void Average_WhenOnlyTwoMinutesReceived_ShouldReportRealDuration()
        {
            var points = Series(13, 10, _ => 0.5);
            var average = UsageTileMath.Average(points, _End, TimeSpan.FromMinutes(5));
            Assert.That(average!.Value.Minutes, Is.EqualTo(2));
            Assert.That(average.Value.Value, Is.EqualTo(0.5).Within(1e-9));
        }

        void Bands_WhenThresholdsGiven_ShouldBeOrderedAndClamped(double warning, double critical, double expectedWarning, double expectedCritical)
        {
            var bands = UsageTileMath.Bands(warning, critical);
            Assert.That(bands.Warning, Is.EqualTo(expectedWarning).Within(1e-9));
            Assert.That(bands.Critical, Is.EqualTo(expectedCritical).Within(1e-9));
        }

        void Polar_WhenQuarter_ShouldBeRightOfCentre()
        {
            var (x, y) = UsageTileMath.Polar(50, 40, 0.25);
            Assert.That(x, Is.EqualTo(90).Within(1e-9));
            Assert.That(y, Is.EqualTo(50).Within(1e-9));
        }

        void Display_WhenRam_ShouldBeGigabytesWithCommaAndOneDecimal()
        {
            const long sixteenGigabytes = 16L * 1024 * 1024 * 1024;
            Assert.That(UsageTileMath.Display(0.76, sixteenGigabytes, _French), Is.EqualTo(("12,2", "Go")));
            Assert.That(UsageTileMath.Text(0.92, sixteenGigabytes, _French), Is.EqualTo("14,7 Go"));
        }

        void Average_WhenPointsOlderThanWindow_ShouldIgnoreThem()
        {
            var points = Series(60, 10, i => i < 20 ? 1.0 : 0.1);
            var average = UsageTileMath.Average(points, _End, TimeSpan.FromMinutes(5));
            Assert.That(average!.Value.Value, Is.EqualTo(0.1).Within(1e-9));
        }

        void AreaPath_WhenFivePoints_ShouldCloseAtBottomAndHoldNoComma()
        {
            var pts = UsageTileMath.Spread([0.2, 0.5, 0.3, 0.6, 0.4], 10, 80, 0, 100);
            var area = UsageTileMath.AreaPath(pts, 0, 100, 100);
            Assert.That(area, Does.StartWith("M0,80 L10,80 C").And.EndWith("L100,100 L0,100 Z"));
        }

        void PeakHasArc_WhenGapUnderFourDegrees_ShouldBeFalse()
        {
            Assert.That(UsageTileMath.PeakHasArc(0.22, 0.225), Is.False);
            Assert.That(UsageTileMath.PeakHasArc(0.22, 0.81), Is.True);
        }

        void Normalize_WhenUnknownOrMissing_ShouldReturnNull()
        {
            Assert.That(UsageTileStyles.Normalize(5), Is.Null);
            Assert.That(UsageTileStyles.Normalize(null), Is.Null);
        }

        void Recent_WhenMoreThanFive_ShouldKeepLastFiveInOrderWithoutGaps()
        {
            var points = Series(8, 10, i => i == 6 ? null : i / 10.0);
            Assert.That(UsageTileMath.Recent(points), Is.EqualTo(new[] { 0.2, 0.3, 0.4, 0.5, 0.7 }));
        }

        void RecentPoints_WhenGapsAndMoreThanCount_ShouldKeepValueAndTimeOfTheLastOnes()
        {
            var points = Series(14, 3, i => i == 12 ? null : i / 20.0);
            var recent = UsageTileMath.RecentPoints(points, 10);
            Assert.Multiple(() =>
            {
                Assert.That(recent, Has.Count.EqualTo(10));
                Assert.That(recent[^1].Value, Is.EqualTo(0.65).Within(1e-9));
                Assert.That(recent[^1].At, Is.EqualTo(_End - TimeSpan.FromSeconds(0)), "le trou est écarté, l'heure reste celle du relevé");
                Assert.That(recent.Select(r => r.Value), Is.EqualTo(UsageTileMath.Recent(points, 10)));
                Assert.That(UsageTileMath.RecentPoints(Series(3, 3, _ => 0.5), 10), Has.Count.EqualTo(3), "fiche juste ouverte : autant de relevés que connus");
            });
        }

        void PeakWhen_WhenTodayYesterdayOrOlder_ShouldSayTimeWithTheRightDay()
        {
            static DateTimeOffset Local(int day, int hour, int minute) => new(new DateTime(2026, 11, day, hour, minute, 0, DateTimeKind.Local));
            var now = Local(2, 16, 0);
            Assert.Multiple(() =>
            {
                Assert.That(UsageTileMath.PeakWhen(Local(2, 14, 20), now), Is.EqualTo("à 14:20"));
                Assert.That(UsageTileMath.PeakWhen(Local(2, 0, 5), now), Is.EqualTo("à 00:05"));
                Assert.That(UsageTileMath.PeakWhen(Local(1, 23, 5), now), Is.EqualTo("hier à 23:05"));
                Assert.That(UsageTileMath.PeakWhen(Local(1, 16, 1), Local(2, 0, 10)), Is.EqualTo("hier à 16:01"), "la veille se compte en jours, pas en 24 h");
                Assert.That(UsageTileMath.PeakWhen(Local(1, 23, 5), Local(1, 23, 59)), Is.EqualTo("à 23:05"));
                Assert.That(UsageTileMath.PeakWhen(new DateTimeOffset(new DateTime(2026, 10, 30, 23, 5, 0, DateTimeKind.Local)), now), Does.StartWith("30/10").And.EndWith("23:05"));
            });
        }

        void PeakLabelSize_WhenLongerText_ShouldGrowAndKeepThreeLines()
        {
            var (shortW, shortH) = UsageTileMath.PeakLabelSize("Max 24 h", "9 %", "à 14:20");
            var (longW, longH) = UsageTileMath.PeakLabelSize("Max 24 h", "12,2 Go", "hier à 23:05");
            Assert.Multiple(() =>
            {
                Assert.That(longW, Is.GreaterThan(shortW));
                Assert.That(longW, Is.LessThan(104), "tient dans le cercle de 104 px");
                Assert.That(shortH, Is.EqualTo(40));
                Assert.That(longH, Is.EqualTo(40));
                Assert.That(UsageTileMath.PeakLabelSize("Max 24 h", "9 %", "").Height, Is.EqualTo(28), "sans heure connue : deux lignes");
            });
        }

        void AgeSeconds_WhenAgainstLatest_ShouldRoundToSecondAndNeverGoNegative()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UsageTileMath.AgeSeconds(_End, _End), Is.EqualTo(0));
                Assert.That(UsageTileMath.AgeSeconds(_End - TimeSpan.FromSeconds(6), _End), Is.EqualTo(6));
                Assert.That(UsageTileMath.AgeSeconds(_End - TimeSpan.FromSeconds(2.6), _End), Is.EqualTo(3));
                Assert.That(UsageTileMath.AgeSeconds(_End + TimeSpan.FromSeconds(4), _End), Is.EqualTo(0));
            });
        }

        void HitBands_WhenTenPoints_ShouldCutHalfWayAndReachTheEdges()
        {
            var xs = UsageTileMath.Spread(Enumerable.Repeat(0.5, 10).ToList(), 21.6, 60.8, 14, 90).Select(p => p.X).ToList();
            var bands = UsageTileMath.HitBands(xs, 14, 90);
            Assert.Multiple(() =>
            {
                Assert.That(bands, Has.Count.EqualTo(10));
                Assert.That(bands[0].Left, Is.EqualTo(14));
                Assert.That(bands[^1].Right, Is.EqualTo(90));
                for (var i = 0; i < 9; i++)
                    Assert.That(bands[i].Right, Is.EqualTo(bands[i + 1].Left), "sans trou ni recouvrement");
                for (var i = 1; i < 9; i++)
                    Assert.That(bands[i].Right - bands[i].Left, Is.GreaterThanOrEqualTo(6).And.EqualTo(60.8 / 9).Within(1e-9), "au moins 6 px par zone");
                Assert.That(UsageTileMath.HitBands([52.0], 14, 90)[0], Is.EqualTo((14.0, 90.0)));
            });
        }

        void LabelOrigin_WhenNearRightEdgeOrTop_ShouldStayInsideTheSquare()
        {
            var (w, h) = UsageTileMath.LabelSize("12,2\u00A0Go", "il y a 12 s");
            var right = UsageTileMath.LabelOrigin(90, 60, w, h, true, 104);
            var top = UsageTileMath.LabelOrigin(50, 6, w, h, true, 104);
            var middle = UsageTileMath.LabelOrigin(50, 70, w, h, true, 104);
            Assert.Multiple(() =>
            {
                Assert.That(right.X + w, Is.LessThanOrEqualTo(102));
                Assert.That(top.Y, Is.GreaterThanOrEqualTo(2));
                Assert.That(middle.X, Is.EqualTo(50 - w / 2).Within(1e-9), "centrée sur le point");
                Assert.That(middle.Y, Is.EqualTo(70 - 8 - h).Within(1e-9), "au-dessus du point");
            });
        }

        void ArcPath_WhenMoreThanHalf_ShouldSetLargeArcFlagAndUseInvariantDecimals()
        {
            var path = UsageTileMath.ArcPath(52, 47, 0, 0.76);
            Assert.That(path, Does.StartWith("M52,5 A47,47 0 1 1 "));
        }

        void Average_WhenOnlyGaps_ShouldReturnNull() =>
            Assert.That(UsageTileMath.Average(Series(5, 10, _ => null), _End, TimeSpan.FromMinutes(5)), Is.Null);

        void Average_WhenSingleFreshPoint_ShouldReportOneMinute() =>
            Assert.That(UsageTileMath.Average(Series(1, 10, _ => 0.7), _End, TimeSpan.FromMinutes(5))!.Value.Minutes, Is.EqualTo(1));

        void Tone_WhenDefaultThresholds_ShouldPickState(double fraction, string expected) =>
            Assert.That(UsageTileMath.Tone(fraction, 70, 90), Is.EqualTo(expected));

        void Degrees_WhenFractionGiven_ShouldMapToCircle(double fraction, double expected) =>
            Assert.That(UsageTileMath.Degrees(fraction), Is.EqualTo(expected).Within(1e-9));

        void Display_WhenCpu_ShouldBeWholePercent() =>
            Assert.That(UsageTileMath.Display(0.374, null, _French), Is.EqualTo(("37", "%")));

        void Effective_WhenNumberGiven_ShouldKeepKnownStyleElseDefault(int number, UsageTileStyle expected) =>
            Assert.That(UsageTileStyles.Effective(number), Is.EqualTo(expected));

        void All_ShouldListFourStylesInBoardOrder() =>
            Assert.That(UsageTileStyles.All.Select(s => (int)s), Is.EqualTo(new[] { 1, 2, 3, 4 }));

        void Recent_WhenValueAboveOne_ShouldClamp() => Assert.That(UsageTileMath.Recent(Series(1, 10, _ => 1.4)), Is.EqualTo(new[] { 1.0 }));

        void Smooth_WhenNoPoint_ShouldBeEmpty() => Assert.That(UsageTileMath.Smooth([]), Is.Empty);
    }
}
