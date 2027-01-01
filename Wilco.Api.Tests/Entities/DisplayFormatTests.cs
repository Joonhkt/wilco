using System.Globalization;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DisplayFormatTests
{
    [Test]
    public void Of_WhenAfterALiteralDe_ShouldNeverBeWrittenInTheSources()
    {
        // "Fiche de {0}" with Of(nom) gave "Fiche de de X"; Of already carries the "de" (or "d'").
        var doubled = Directory.EnumerateFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.line, @"T\(""[^""]*\b(?:de|d') \{\d\}[^""]*""[^;]*DisplayFormat\.Of\(") && !x.line.Contains("{1}", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();

        Assert.That(doubled, Is.Empty);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DateFormats_ShouldGiveTheLocalDateAndTime", DateFormats_ShouldGiveTheLocalDateAndTime),
            ("NextRun_WhenItIsNextYear_ShouldSayTheYear", NextRun_WhenItIsNextYear_ShouldSayTheYear),
            ("AmountIsSingular_WhenUnderTwoOnceRounded_ShouldAgreeTheVerb", AmountIsSingular_WhenUnderTwoOnceRounded_ShouldAgreeTheVerb),
            ("CompactPercent_WhenBigFigure_ShouldDropDecimalsAboveTenPercent", CompactPercent_WhenBigFigure_ShouldDropDecimalsAboveTenPercent),
            ("Of_WhenInEnglish_ShouldGiveTheNameAloneForTheTranslatedOf", Of_WhenInEnglish_ShouldGiveTheNameAloneForTheTranslatedOf),
            ("DecimalBytes_WhenDockerSize_ShouldKeepTheFigureDockerPrinted", DecimalBytes_WhenDockerSize_ShouldKeepTheFigureDockerPrinted),
            ("""Bytes_ShouldUseFrenchBinaryUnits (0L, "0 o")""", () => Bytes_ShouldUseFrenchBinaryUnits(0L, "0 o")),
            ("""Bytes_ShouldUseFrenchBinaryUnits (512L, "512 o")""", () => Bytes_ShouldUseFrenchBinaryUnits(512L, "512 o")),
            ("""Bytes_ShouldUseFrenchBinaryUnits (1536L, "1,5 Ko")""", () => Bytes_ShouldUseFrenchBinaryUnits(1536L, "1,5 Ko")),
            ("""Bytes_ShouldUseFrenchBinaryUnits (53687091200L, "50,0 Go")""", () => Bytes_ShouldUseFrenchBinaryUnits(53687091200L, "50,0 Go")),
            ("""Bytes_ShouldUseFrenchBinaryUnits (1759218604441L, "1,6 To")""", () => Bytes_ShouldUseFrenchBinaryUnits(1759218604441L, "1,6 To")),
            ("""WholePercent_ShouldFollowTheLanguage ("fr", "36 %")""", () => WholePercent_ShouldFollowTheLanguage("fr", "36 %")),
            ("""WholePercent_ShouldFollowTheLanguage ("en", "36%")""", () => WholePercent_ShouldFollowTheLanguage("en", "36%")),
            ("""Points_ShouldWriteAGapInPointsNotInPercent ("fr", 0.556, "55,6 points")""", () => Points_ShouldWriteAGapInPointsNotInPercent("fr", 0.556, true, "55,6 points")),
            ("""Points_ShouldWriteAGapInPointsNotInPercent ("en", 0.556, "55.6 points")""", () => Points_ShouldWriteAGapInPointsNotInPercent("en", 0.556, true, "55.6 points")),
            ("""Points_ShouldWriteAGapInPointsNotInPercent ("fr", 0.556, whole, "56 points")""", () => Points_ShouldWriteAGapInPointsNotInPercent("fr", 0.556, false, "56 points")),
            ("""OsType_WhenKnownOrContainer_ShouldBeReadable ("l26", "Linux")""", () => OsType_WhenKnownOrContainer_ShouldBeReadable("l26", "Linux")),
            ("""OsType_WhenKnownOrContainer_ShouldBeReadable ("win11", "Windows 11 / 2022 / 2025")""", () => OsType_WhenKnownOrContainer_ShouldBeReadable("win11", "Windows 11 / 2022 / 2025")),
            ("""OsType_WhenKnownOrContainer_ShouldBeReadable ("debian", "Debian")""", () => OsType_WhenKnownOrContainer_ShouldBeReadable("debian", "Debian")),
            ("OsType_WhenKnownOrContainer_ShouldBeReadable (null, null)", () => OsType_WhenKnownOrContainer_ShouldBeReadable(null, null)),
            ("""UsageLevel_ShouldFollowUsageThresholds (0.5, "usage-ok")""", () => UsageLevel_ShouldFollowUsageThresholds(0.5, "usage-ok")),
            ("""UsageLevel_ShouldFollowUsageThresholds (0.7, "usage-warning")""", () => UsageLevel_ShouldFollowUsageThresholds(0.7, "usage-warning")),
            ("""UsageLevel_ShouldFollowUsageThresholds (0.95, "usage-critical")""", () => UsageLevel_ShouldFollowUsageThresholds(0.95, "usage-critical")),
            ("""Of_WhenTheNameStartsWithAVowel_ShouldElide ("Éole Énergie", "d'Éole Énergie")""", () => Of_WhenTheNameStartsWithAVowel_ShouldElide("Éole Énergie", "d'Éole Énergie")),
            ("""Of_WhenTheNameStartsWithAVowel_ShouldElide ("ACME Industrie", "d'ACME Industrie")""", () => Of_WhenTheNameStartsWithAVowel_ShouldElide("ACME Industrie", "d'ACME Industrie")),
            ("""Of_WhenTheNameStartsWithAVowel_ShouldElide ("Boréal Distribution", "de Boréal Distribution")""", () => Of_WhenTheNameStartsWithAVowel_ShouldElide("Boréal Distribution", "de Boréal Distribution")),
            ("""Of_WhenTheNameStartsWithAVowel_ShouldElide ("Hôtel Dupont", "de Hôtel Dupont")""", () => Of_WhenTheNameStartsWithAVowel_ShouldElide("Hôtel Dupont", "de Hôtel Dupont")),
            ("""Pbs_WhenTheNameAlreadySaysPbs_ShouldNotRepeatIt ("PBS Paris", "PBS Paris")""", () => Pbs_WhenTheNameAlreadySaysPbs_ShouldNotRepeatIt("PBS Paris", "PBS Paris")),
            ("""Pbs_WhenTheNameAlreadySaysPbs_ShouldNotRepeatIt ("backup-01", "PBS backup-01")""", () => Pbs_WhenTheNameAlreadySaysPbs_ShouldNotRepeatIt("backup-01", "PBS backup-01")),
            ("""Amounts_ShouldShareTheUnitOfTheLargest (new long[] { 0 }, "0 o")""", () => Amounts_ShouldShareTheUnitOfTheLargest(new long[] { 0 }, "0 o")),
            ("""Amounts_ShouldShareTheUnitOfTheLargest (new long[] { 2684354560 }, "2,5 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargest(new long[] { 2684354560 }, "2,5 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargest (new long[] { 62277025792 }, "58 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargest(new long[] { 62277025792 }, "58 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargest (new long[] { 204010946560, 204010946560 }, "190 + 190 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargest(new long[] { 204010946560, 204010946560 }, "190 + 190 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargest (new long[] { -5 }, "0 o")""", () => Amounts_ShouldShareTheUnitOfTheLargest(new long[] { -5 }, "0 o")),
            ("""MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte (512L, "512 Mo")""", () => MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte(512L, "512 Mo")),
            ("""MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte (1024L, "1 Go")""", () => MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte(1024L, "1 Go")),
            ("""MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte (1536L, "1,5 Go")""", () => MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte(1536L, "1,5 Go")),
            ("""GbFromMb_ShouldGiveGigabytesWithoutUnit (22528L, "22")""", () => GbFromMb_ShouldGiveGigabytesWithoutUnit(22528L, "22")),
            ("""GbFromMb_ShouldGiveGigabytesWithoutUnit (1536L, "1,5")""", () => GbFromMb_ShouldGiveGigabytesWithoutUnit(1536L, "1,5")),
            ("""GbFromMb_ShouldGiveGigabytesWithoutUnit (1100L, "1,1")""", () => GbFromMb_ShouldGiveGigabytesWithoutUnit(1100L, "1,1")),
            ("""GbFromMb_ShouldGiveGigabytesWithoutUnit (0L, "0")""", () => GbFromMb_ShouldGiveGigabytesWithoutUnit(0L, "0")),
            ("""WholePercent_ShouldClampOnlyWhenAsked (0.283, true, "28 %")""", () => WholePercent_ShouldClampOnlyWhenAsked(0.283, true, "28 %")),
            ("""WholePercent_ShouldClampOnlyWhenAsked (1.5, true, "100 %")""", () => WholePercent_ShouldClampOnlyWhenAsked(1.5, true, "100 %")),
            ("""WholePercent_ShouldClampOnlyWhenAsked (1.5, false, "150 %")""", () => WholePercent_ShouldClampOnlyWhenAsked(1.5, false, "150 %")),
            ("""WholePercent_ShouldClampOnlyWhenAsked (-0.2, true, "0 %")""", () => WholePercent_ShouldClampOnlyWhenAsked(-0.2, true, "0 %")),
            ("""WholePercent_ShouldClampOnlyWhenAsked (0.125, true, "13 %")""", () => WholePercent_ShouldClampOnlyWhenAsked(0.125, true, "13 %")),
            ("""CssWidth_ShouldBeInvariantAndClamped (0.425, "42.5%")""", () => CssWidth_ShouldBeInvariantAndClamped(0.425, "42.5%")),
            ("""CssWidth_ShouldBeInvariantAndClamped (1.2, "100%")""", () => CssWidth_ShouldBeInvariantAndClamped(1.2, "100%")),
            ("""CssWidth_ShouldBeInvariantAndClamped (-1, "0%")""", () => CssWidth_ShouldBeInvariantAndClamped(-1, "0%")),
            ("Ratio_WhenTotalZero_ShouldBeZero", Ratio_WhenTotalZero_ShouldBeZero),
            ("Gib_WhenMissing_ShouldGiveTheFallbackText", Gib_WhenMissing_ShouldGiveTheFallbackText),
            ("Gib_WhenKnown_ShouldFollowTheCultureAndFormat", Gib_WhenKnown_ShouldFollowTheCultureAndFormat),
            ("ByteUnitsBinary_ShouldGiveTheBinaryFactor ('K', 1024L)", () => ByteUnitsBinary_ShouldGiveTheBinaryFactor('K', 1024L)),
            ("ByteUnitsBinary_ShouldGiveTheBinaryFactor ('g', 1073741824L)", () => ByteUnitsBinary_ShouldGiveTheBinaryFactor('g', 1073741824L)),
            ("ByteUnitsBinary_ShouldGiveTheBinaryFactor ('P', 1125899906842624L)", () => ByteUnitsBinary_ShouldGiveTheBinaryFactor('P', 1125899906842624L)),
            ("ByteUnitsBinary_ShouldGiveTheBinaryFactor ('B', 1L)", () => ByteUnitsBinary_ShouldGiveTheBinaryFactor('B', 1L)));


        void AmountIsSingular_WhenUnderTwoOnceRounded_ShouldAgreeTheVerb()
        {
            // PO: "1 Go ne tiennent sur aucun nœud" → "1 Go ne tient".
            const long gib = 1L << 30;
            Assert.Multiple(() =>
            {
                Assert.That(DisplayFormat.AmountIsSingular(gib), Is.True, "1 Go");
                Assert.That(DisplayFormat.AmountIsSingular(gib + gib / 2), Is.True, "1,5 Go");
                Assert.That(DisplayFormat.AmountIsSingular(2 * gib - 1), Is.False, "affiché 2 Go");
                Assert.That(DisplayFormat.AmountIsSingular(8 * gib), Is.False, "8 Go");
                Assert.That(DisplayFormat.AmountIsSingular(512L << 20), Is.False, "512 Mo");
                Assert.That(string.Format(CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Placement_NoRoomAnywhereOne, DisplayFormat.Amount(gib), "0 o"),
                    Does.StartWith("1 Go ne tient sur aucun nœud"));
            });
        }
        void DateFormats_ShouldGiveTheLocalDateAndTime()
        {
            var local = new DateTime(2026, 9, 11, 23, 32, 30, DateTimeKind.Unspecified);
            var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
            Assert.Multiple(() =>
            {
                Assert.That(DisplayFormat.Date(at), Is.EqualTo("11/09/2026"));
                Assert.That(DisplayFormat.ShortDate(at), Is.EqualTo("11/09"));
                Assert.That(DisplayFormat.Time(at), Is.EqualTo("23:32"));
                Assert.That(DisplayFormat.TimeSeconds(at), Is.EqualTo("23:32:30"));
                Assert.That(DisplayFormat.ShortDateTime(at), Is.EqualTo("11/09 23:32"));
                Assert.That(DisplayFormat.DateMinutes(at), Is.EqualTo("11/09/2026 23:32"));
            });
        }

        void NextRun_WhenItIsNextYear_ShouldSayTheYear()
        {
            var year = DateTime.Now.Year;
            var (now, next) = (new DateTime(year, 6, 15, 2, 0, 0, DateTimeKind.Local), new DateTime(year + 1, 1, 2, 2, 0, 0, DateTimeKind.Local));
            Assert.Multiple(() =>
            {
                Assert.That(DisplayFormat.NextRun(now), Does.EndWith(" 15/06 02:00"));
                Assert.That(DisplayFormat.NextRun(next), Does.EndWith($" 02/01/{year + 1} 02:00"));
                Assert.That(DisplayFormat.ShortDateTime(next), Is.EqualTo($"02/01/{year + 1} 02:00"));
            });
        }

        void CompactPercent_WhenBigFigure_ShouldDropDecimalsAboveTenPercent()
        {
            var fautes = new List<string>();
            foreach (var (fraction, expected) in CompactPercent_WhenBigFigure_ShouldDropDecimalsAboveTenPercentCases)
            {
                try { Check(fraction, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({fraction}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(double fraction, string expected)
            {
                Assert.That(DisplayFormat.CompactPercent(fraction), Is.EqualTo(expected));
            }
        }

        void Of_WhenInEnglish_ShouldGiveTheNameAloneForTheTranslatedOf()
        {
            var previous = System.Globalization.CultureInfo.CurrentUICulture;
            System.Globalization.CultureInfo.CurrentUICulture = global::Entities.Localization.Languages.EnglishCulture;
            try
            {
                Assert.That(DisplayFormat.Of("Delta Santé"), Is.EqualTo("Delta Santé"), "« the VMs of Delta Santé », jamais « of de Delta »");
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentUICulture = previous;
            }
        }

        // Docker writes "1.3GB" (decimal): the cleanup must show "1,3 Go", not "1,2 Go" (1.3e9 / 1024^3).
        void DecimalBytes_WhenDockerSize_ShouldKeepTheFigureDockerPrinted()
        {
            var freed = DockerOutput.Reclaimed("Total reclaimed space: 1.3GB");
            Assert.That(DisplayFormat.DecimalBytes(freed!.Value).Replace('\u00A0', ' ').Replace('\u202F', ' '), Is.EqualTo("1,3 Go"));
            Assert.That(DisplayFormat.DecimalBytes(0), Is.EqualTo("0 o"));
            Assert.That(DisplayFormat.DecimalBytes(3400).Replace('\u00A0', ' ').Replace('\u202F', ' '), Is.EqualTo("3,4 Ko"));
        }

        void Bytes_ShouldUseFrenchBinaryUnits(long bytes, string expected) =>
            Assert.That(DisplayFormat.Bytes(bytes).Replace(' ', ' ').Replace(' ', ' '), Is.EqualTo(expected));

        // <summary>"36 %" in French, "36%" in English.</summary>
        void WholePercent_ShouldFollowTheLanguage(string language, string expected) =>
            Assert.That(LanguageScope.Render(language, () => DisplayFormat.WholePercent(0.36)), Is.EqualTo(expected));

        // <summary>RAM gap between nodes: "55,6 points", never "55,6 %".</summary>
        void Points_ShouldWriteAGapInPointsNotInPercent(string language, double gap, bool decimals, string expected) =>
            Assert.That(LanguageScope.Render(language, () => DisplayFormat.Points(gap, decimals)), Is.EqualTo(expected));

        void OsType_WhenKnownOrContainer_ShouldBeReadable(string? osType, string? expected) =>
            Assert.That(DisplayFormat.OsType(osType), Is.EqualTo(expected));

        void UsageLevel_ShouldFollowUsageThresholds(double fraction, string expected) =>
            Assert.That(DisplayFormat.UsageLevel(fraction), Is.EqualTo(expected));

        void Of_WhenTheNameStartsWithAVowel_ShouldElide(string name, string expected) =>
            Assert.That(DisplayFormat.Of(name), Is.EqualTo(expected));

        void Pbs_WhenTheNameAlreadySaysPbs_ShouldNotRepeatIt(string name, string expected) =>
            Assert.That(DisplayFormat.Pbs(name), Is.EqualTo(expected));

        void Amounts_ShouldShareTheUnitOfTheLargest(long[] values, string expected) =>
            Assert.That(DisplayFormat.Amounts(values), Is.EqualTo(expected));

        void MemoryMb_ShouldSwitchToGigabytesFromOneGigabyte(long megabytes, string expected) =>
            Assert.That(DisplayFormat.MemoryMb(megabytes), Is.EqualTo(expected));

        // <summary>Lab: "22 / 32 Go", a decimal only when the division is not exact.</summary>
        void GbFromMb_ShouldGiveGigabytesWithoutUnit(long megabytes, string expected) =>
            Assert.That(DisplayFormat.GbFromMb(megabytes), Is.EqualTo(expected));

        void WholePercent_ShouldClampOnlyWhenAsked(double fraction, bool clamp, string expected) =>
            Assert.That(DisplayFormat.WholePercent(fraction, clamp), Is.EqualTo(expected));

        void CssWidth_ShouldBeInvariantAndClamped(double fraction, string expected) =>
            Assert.That(DisplayFormat.CssWidth(fraction), Is.EqualTo(expected));

        void Ratio_WhenTotalZero_ShouldBeZero() => Assert.That(DisplayFormat.Ratio(10, 0), Is.Zero);

        void Gib_WhenMissing_ShouldGiveTheFallbackText() => Assert.That(DisplayFormat.Gib(null, "inconnu", CultureInfo.InvariantCulture), Is.EqualTo("inconnu"));

        void Gib_WhenKnown_ShouldFollowTheCultureAndFormat()
        {
            const double bytes = 8.06 * 1073741824;
            Assert.That(DisplayFormat.Gib(bytes, "?", CultureInfo.InvariantCulture), Is.EqualTo("8.1"));
            Assert.That(DisplayFormat.Gib(bytes, "?", CultureInfo.GetCultureInfo("fr-FR")), Is.EqualTo("8,1"));
            Assert.That(DisplayFormat.Gib(bytes, "?", CultureInfo.GetCultureInfo("fr-FR"), "0.00"), Is.EqualTo("8,06"));
        }

        void ByteUnitsBinary_ShouldGiveTheBinaryFactor(char letter, long expected) => Assert.That(ByteUnits.Binary(letter), Is.EqualTo(expected));
    }

    private static readonly (double fraction, string expected)[] CompactPercent_WhenBigFigure_ShouldDropDecimalsAboveTenPercentCases =
    [
        (0.234, "23 %"),
        (0.4749, "47 %"),
        (0.1, "10 %"),
        (0.0996, "10 %"),
        (0.062, "6,2 %"),
        (0.004, "0,4 %"),
        (0.02, "2 %"),
        (0, "0 %"),
        (1.5, "100 %"),
    ];

    [Test]
    public void DayAt_WhenTheDateIsInAnotherYear_ShouldSayTheYear()
    {
        var now = new DateTimeOffset(new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Local));

        Assert.Multiple(() =>
        {
            Assert.That(DisplayFormat.DayAt(new DateTimeOffset(new DateTime(2026, 12, 31, 3, 0, 0, DateTimeKind.Local)), now), Is.EqualTo("31/12 à 03:00"));
            Assert.That(DisplayFormat.DayAt(new DateTimeOffset(new DateTime(2027, 12, 31, 3, 0, 0, DateTimeKind.Local)), now), Is.EqualTo("31/12/2027 à 03:00"));
            Assert.That(DisplayFormat.DayAt(new DateTimeOffset(new DateTime(2025, 10, 3, 14, 20, 0, DateTimeKind.Local)), now), Is.EqualTo("03/10/2025 à 14:20"));
        });
    }
}
