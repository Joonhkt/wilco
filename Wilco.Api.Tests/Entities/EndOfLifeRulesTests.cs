using Entities.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>End of support from endoflife.date: branches of a product, that of a version, its state, the recommended version.</summary>
[TestFixture]
public sealed class EndOfLifeRulesTests
{
    private static readonly DateOnly _Today = new(2026, 10, 22);

    // Real response of /api/php.json (reduced): end of support as a date, LTS as a boolean.
    private const string Php =
        """
        [{"cycle":"8.3","releaseDate":"2023-11-23","support":"2025-12-31","eol":"2027-12-31","latest":"8.3.26","latestReleaseDate":"2025-09-25","lts":false},
         {"cycle":"7.4","releaseDate":"2019-11-28","support":"2021-11-28","eol":"2022-11-28","latest":"7.4.33","latestReleaseDate":"2022-11-03","lts":false},
         {"cycle":"8.4","releaseDate":"2024-11-21","support":"2026-12-31","eol":"2028-12-31","latest":"8.4.13","latestReleaseDate":"2025-09-25","lts":false}]
        """;

    // /api/mssqlserver.json: service pack in the branch, template left in the label; /api/dotnet.json: "Core __RELEASE_CYCLE__".
    private const string Labels =
        """
        [{"cycle":"12.0-sp3","releaseLabel":"2014 '__CODENAME__' SP3","releaseDate":"2018-10-30","eol":"2024-07-09","lts":false},
         {"cycle":"3.1","releaseLabel":"Core __RELEASE_CYCLE__","releaseDate":"2019-12-03","eol":"2022-12-13","lts":true},
         {"cycle":"13","releaseDate":"2025-08-09","eol":false,"lts":"2026-01-01"},
         {"cycle":12.2,"releaseDate":"2024-01-01","eol":true}]
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Advice_WhenEndOfLife_ShouldGiveTheOldestBranchStillSupportedBeyondTheMargin", Advice_WhenEndOfLife_ShouldGiveTheOldestBranchStillSupportedBeyondTheMargin),
            ("Parse_WhenRealAnswer_ShouldReadDatesFlagsAndLabels", Parse_WhenRealAnswer_ShouldReadDatesFlagsAndLabels),
            ("CycleOf_WhenSqlServerOrWindowsServer_ShouldUseServicePackAndRelease", CycleOf_WhenSqlServerOrWindowsServer_ShouldUseServicePackAndRelease),
            ("Status_WhenEolDate_ShouldTellEndedSinceOrSupportedUntil", Status_WhenEolDate_ShouldTellEndedSinceOrSupportedUntil),
            ("""CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt ("7.4.3", "7.4")""", () => CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt("7.4.3", "7.4")),
            ("""CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt ("8.3.26", "8.3")""", () => CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt("8.3.26", "8.3")),
            ("""CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt ("9.0.1", null)""", () => CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt("9.0.1", null)),
            ("""Latest_WhenEndOfLife_ShouldGiveTheNewestSupportedBranch ("ubuntu", "20.04", "26.04")""", () => Latest_WhenEndOfLife_ShouldGiveTheNewestSupportedBranch("ubuntu", "20.04", "26.04")),
            ("""Latest_WhenEndOfLife_ShouldGiveTheNewestSupportedBranch ("php", "7.4.3", "8.5")""", () => Latest_WhenEndOfLife_ShouldGiveTheNewestSupportedBranch("php", "7.4.3", "8.5")),
            ("Advice_WhenMarginLonger_ShouldSkipBranchesEndingTooSoon", Advice_WhenMarginLonger_ShouldSkipBranchesEndingTooSoon));

        void Advice_WhenEndOfLife_ShouldGiveTheOldestBranchStillSupportedBeyondTheMargin()
        {
            var fautes = new List<string>();
            foreach (var (product, current, expected) in Advice_WhenEndOfLife_ShouldGiveTheOldestBranchStillSupportedBeyondTheMarginCases)
            {
                try { Check(product, current, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({product}, {current}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string product, string current, string expected)
            {
                Assert.That(EndOfLifeRules.Advice(EndOfLifeRules.Parse(FakeVulnerabilityApi.Product(product)!), current, _Today, 6)?.Cycle, Is.EqualTo(expected));
            }
        }

        void Parse_WhenRealAnswer_ShouldReadDatesFlagsAndLabels()
        {
            var cycles = EndOfLifeRules.Parse(Labels);

            Assert.Multiple(() =>
            {
                Assert.That(cycles[0], Is.EqualTo(new EndOfLifeCycle("12.0-sp3", "2014 SP3", new DateOnly(2018, 10, 30), new DateOnly(2024, 7, 9), true, false, null)));
                Assert.That(EndOfLifeRules.Shown(cycles[1]), Is.EqualTo("Core 3.1"));
                Assert.That(cycles[2], Is.EqualTo(new EndOfLifeCycle("13", null, new DateOnly(2025, 8, 9), null, false, true, new DateOnly(2026, 1, 1))), "LTS daté");
                Assert.That(cycles[3].Cycle, Is.EqualTo("12.2"), "branche en nombre");
                Assert.That(cycles[3].Ended, Is.True, "fin sans date");
                Assert.That(EndOfLifeRules.Parse("{\"message\":\"not found\"}"), Is.Empty);
            });
        }

        void CycleOf_WhenSqlServerOrWindowsServer_ShouldUseServicePackAndRelease()
        {
            var sql = EndOfLifeRules.Parse(FakeVulnerabilityApi.Product("mssqlserver")!);
            var windows = EndOfLifeRules.Parse(FakeVulnerabilityApi.Product("windows-server")!);

            Assert.Multiple(() =>
            {
                Assert.That(EndOfLifeRules.CycleOf(sql, "12.0.6024.0 SP3")?.Cycle, Is.EqualTo("12.0-sp3"));
                Assert.That(EndOfLifeRules.CycleOf(sql, "14.0.3465.1")?.Cycle, Is.EqualTo("14.0"));
                Assert.That(EndOfLifeRules.CycleOf(windows, "2012-r2")?.Cycle, Is.EqualTo("2012-r2"));
                Assert.That(EndOfLifeRules.CycleOf(windows, "2022")?.Cycle, Is.EqualTo("2022"));
            });
        }

        void Status_WhenEolDate_ShouldTellEndedSinceOrSupportedUntil()
        {
            var cycles = EndOfLifeRules.Parse(Php);

            Assert.Multiple(() =>
            {
                Assert.That(EndOfLifeRules.Status(cycles, "7.4.3", _Today), Is.EqualTo(new EndOfLifeStatus(cycles[1], true, new DateOnly(2022, 11, 28))));
                Assert.That(EndOfLifeRules.Status(cycles, "8.3.26", _Today)!.Ended, Is.False);
                Assert.That(EndOfLifeRules.Status(cycles, "8.3.26", new DateOnly(2028, 1, 1))!.Ended, Is.True);
                Assert.That(EndOfLifeRules.Status(cycles, "5.6.40", _Today), Is.Null);
            });
        }

        void CycleOf_WhenVersion_ShouldFindTheLongestBranchThatCarriesIt(string version, string? expected) =>
            Assert.That(EndOfLifeRules.CycleOf(EndOfLifeRules.Parse(Php), version)?.Cycle, Is.EqualTo(expected));

        void Latest_WhenEndOfLife_ShouldGiveTheNewestSupportedBranch(string product, string current, string expected) =>
            Assert.That(EndOfLifeRules.Latest(EndOfLifeRules.Parse(FakeVulnerabilityApi.Product(product)!), current, _Today, 6)?.Cycle, Is.EqualTo(expected));

        void Advice_WhenMarginLonger_ShouldSkipBranchesEndingTooSoon() =>
            Assert.That(EndOfLifeRules.Advice(EndOfLifeRules.Parse(Php), "7.4.3", _Today, 18)?.Cycle, Is.EqualTo("8.4"));
    }

    private static readonly (string product, string current, string expected)[] Advice_WhenEndOfLife_ShouldGiveTheOldestBranchStillSupportedBeyondTheMarginCases =
    [
        ("php", "7.4.3", "8.3"),
        ("nodejs", "16.20.2", "22"),
        ("ubuntu", "20.04", "22.04"),
        ("dotnet", "6.0.25", "10"),
        ("mariadb", "10.3.39", "10.11"),
        ("windows-server", "2012-r2", "2019"),
        ("mssqlserver", "12.0.6024.0 SP3", "14.0"),
    ];
}
