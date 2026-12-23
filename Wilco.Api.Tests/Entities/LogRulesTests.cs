using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Logs: parsing of lines, search, grouping, pattern, histogram, Top and context.</summary>
[TestFixture]
public sealed class LogRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 14, 33, 0, TimeSpan.FromHours(1));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GroupErrors_WhenThreeNodesLackSyslogRight_ShouldGiveOneGroupFirst", GroupErrors_WhenThreeNodesLackSyslogRight_ShouldGiveOneGroupFirst),
            ("ReadOnlyDatacenters_WhenVmsOfTwoDatacentersAreLocked_ShouldGiveEachOnceWithItsCount", ReadOnlyDatacenters_WhenVmsOfTwoDatacentersAreLocked_ShouldGiveEachOnceWithItsCount),
            ("ParseText_WhenSyslogShortFormat_ShouldReadTimeHostAndLevel", ParseText_WhenSyslogShortFormat_ShouldReadTimeHostAndLevel),
            ("ParseText_WhenShortIsoOrWindows_ShouldReadBoth", ParseText_WhenShortIsoOrWindows_ShouldReadBoth),
            ("Disambiguate_WhenTwoVmsShareAName_ShouldAddTheirIdAndNode", Disambiguate_WhenTwoVmsShareAName_ShouldAddTheirIdAndNode),
            ("SourceId_WhenRoundTripped_ShouldGiveBackTheParts", SourceId_WhenRoundTripped_ShouldGiveBackTheParts),
            ("ParseDocker_WhenNanosecondTimestamps_ShouldReadThem", ParseDocker_WhenNanosecondTimestamps_ShouldReadThem),
            ("ParseSearch_WhenFieldsAndQuotes_ShouldSplitThem", ParseSearch_WhenFieldsAndQuotes_ShouldSplitThem),
            ("Histogram_WhenLinesSpreadOverThePeriod_ShouldCountPerBucket", Histogram_WhenLinesSpreadOverThePeriod_ShouldCountPerBucket),
            ("Group_WhenIdenticalLinesFollowInASource_ShouldMergeThem", Group_WhenIdenticalLinesFollowInASource_ShouldMergeThem),
            ("Group_WhenSourcesInterleaveAndShareASecond_ShouldSortNewestFirstAndLastWrittenFirst", Group_WhenSourcesInterleaveAndShareASecond_ShouldSortNewestFirstAndLastWrittenFirst),
            ("CutFrom_WhenASourceHitsItsLineLimit_ShouldGiveItsFirstTimeAndReadAtTheOldestKept", CutFrom_WhenASourceHitsItsLineLimit_ShouldGiveItsFirstTimeAndReadAtTheOldestKept),
            ("Matches_WhenAllTermsAndFieldsMatch_ShouldBeTrue", Matches_WhenAllTermsAndFieldsMatch_ShouldBeTrue),
            ("Context_WhenLineFound_ShouldGiveTheLinesAround", Context_WhenLineFound_ShouldGiveTheLinesAround),
            ("Top_WhenKeysRepeat_ShouldRankThemByCount", Top_WhenKeysRepeat_ShouldRankThemByCount),
            ("Disambiguate_WhenNamesAreUnique_ShouldKeepThemAndNotConfuseKinds", Disambiguate_WhenNamesAreUnique_ShouldKeepThemAndNotConfuseKinds),
            ("TailStart_WhenTotalExceedsLines_ShouldSkipTheOldest", TailStart_WhenTotalExceedsLines_ShouldSkipTheOldest),
            ("ParseText_WhenDateIsAfterNow_ShouldTakeThePreviousYear", ParseText_WhenDateIsAfterNow_ShouldTakeThePreviousYear),
            ("ParseText_WhenLevelIsForced_ShouldKeepIt", ParseText_WhenLevelIsForced_ShouldKeepIt),
            ("PatternOf_WhenLineHasAddressesAndAccounts_ShouldReplaceThemByStars", PatternOf_WhenLineHasAddressesAndAccounts_ShouldReplaceThemByStars),
            ("LevelOf_WhenPlainMessage_ShouldBeInfo", LevelOf_WhenPlainMessage_ShouldBeInfo),
            ("PatternOf_WhenNumbersFollow_ShouldKeepOneStar", PatternOf_WhenNumbersFollow_ShouldKeepOneStar));

        void GroupErrors_WhenThreeNodesLackSyslogRight_ShouldGiveOneGroupFirst()
        {
            var errors = new List<LogSourceErrorDto>
            {
                new() { SourceId = "c|dc|101|web", Reason = "Lecture impossible" },
                new() { SourceId = "n|dc|pve1", Reason = "droit Sys.Syslog manquant", MissingRight = true },
                new() { SourceId = "n|dc|pve2", Reason = "droit Sys.Syslog manquant", MissingRight = true },
                new() { SourceId = "n|dc|pve3", Reason = "droit Sys.Syslog manquant", MissingRight = true }
            };

            var groups = LogRules.GroupErrors(errors);

            Assert.Multiple(() =>
            {
                Assert.That(groups, Has.Count.EqualTo(2));
                Assert.That(groups[0].MissingRight, Is.True);
                Assert.That(groups[0].SourceIds, Is.EqualTo(new[] { "n|dc|pve1", "n|dc|pve2", "n|dc|pve3" }));
                Assert.That(groups[1].SourceIds, Is.EqualTo(new[] { "c|dc|101|web" }));
            });
        }

        void ReadOnlyDatacenters_WhenVmsOfTwoDatacentersAreLocked_ShouldGiveEachOnceWithItsCount()
        {
            var errors = new List<LogSourceErrorDto>
            {
                new() { SourceId = "v|dc-prod|101", Reason = "Datacenter « Production » en lecture seule", ReadOnly = true },
                new() { SourceId = "v|dc-b|7", Reason = "Datacenter « Datacenter B » en lecture seule", ReadOnly = true },
                new() { SourceId = "v|dc-prod|102", Reason = "Datacenter « Production » en lecture seule", ReadOnly = true },
                new() { SourceId = "v|dc-a|5", Reason = "VM 5 a : agent QEMU absent" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(LogRules.ReadOnlyDatacenters(errors), Is.EqualTo(new[] { new LogReadOnlyDatacenter("dc-prod", 2), new LogReadOnlyDatacenter("dc-b", 1) }));
                Assert.That(LogRules.GroupErrors(errors).Where(g => g.ReadOnly).Select(g => g.SourceIds.Count), Is.EqualTo(new[] { 2, 1 }));
            });
        }

        void ParseText_WhenSyslogShortFormat_ShouldReadTimeHostAndLevel()
        {
            var entries = LogRules.ParseText(
                "-- Journal begins at Sun 2026-10-01 --\nNov 01 14:32:08 pve-paris-2 pvedaemon[1423]: authentication failure; rhost=172.22.0.14 user=admin@pam msg=Authentication failure\n",
                _Now, TimeSpan.FromHours(1));

            Assert.Multiple(() =>
            {
                Assert.That(entries, Has.Count.EqualTo(1));
                Assert.That(entries[0].At, Is.EqualTo(new DateTimeOffset(2026, 11, 1, 14, 32, 8, TimeSpan.FromHours(1))));
                Assert.That(entries[0].Host, Is.EqualTo("pve-paris-2"));
                Assert.That(entries[0].Level, Is.EqualTo(LogLineLevel.Error));
                Assert.That(entries[0].Message, Does.StartWith("pvedaemon[1423]: authentication failure"));
            });
        }

        void ParseText_WhenShortIsoOrWindows_ShouldReadBoth()
        {
            var entries = LogRules.ParseText(
                "2026-11-01T14:20:31+0100 pve-paris-1 pvestatd[1190]: storage 'backup-nas' is not online\r\n2026-11-01 13:12:09 System Service Control Manager (id 7000) The service failed to start",
                _Now, TimeSpan.FromHours(1));

            Assert.Multiple(() =>
            {
                Assert.That(entries, Has.Count.EqualTo(2));
                Assert.That(entries[0].Level, Is.EqualTo(LogLineLevel.Warning));
                Assert.That(entries[0].At.Offset, Is.EqualTo(TimeSpan.FromHours(1)));
                Assert.That(entries[1].Host, Is.Empty);
                Assert.That(entries[1].Level, Is.EqualTo(LogLineLevel.Error));
            });
        }

        void Disambiguate_WhenTwoVmsShareAName_ShouldAddTheirIdAndNode()
        {
            var sources = new List<LogSourceDto>
            {
                Vm(141050, "vm-test-3", "pve-demo2"), Vm(141070, "vm-test-3", "pve-demo3"), Vm(214, "app-demo1", "pve-demo1"),
                new() { Id = "c|dc|214|web", Kind = LogSourceKind.Container, DatacenterId = "dc", DatacenterName = "Labo", Name = "web" },
                new() { Id = "c|dc|215|web", Kind = LogSourceKind.Container, DatacenterId = "dc", DatacenterName = "Labo", Name = "web" }
            };

            var names = LogRules.Disambiguate(sources).Select(s => s.Name).ToList();

            Assert.That(names, Is.EqualTo(new[]
            {
                "vm-test-3 (VM 141050 · pve-demo2)", "vm-test-3 (VM 141070 · pve-demo3)", "app-demo1", "web (VM 214)", "web (VM 215)"
            }));

            // Decorated pill of namesakes: the reason "VM 141050 vm-test-3 : …" still loses the VM name.
            var decorated = LogRules.Disambiguate(sources)[0].Name;
            Assert.That(LogRules.ReasonBesideSource("VM 141050 vm-test-3 : agent QEMU absent", decorated), Is.EqualTo("agent QEMU absent"));
        }

        void SourceId_WhenRoundTripped_ShouldGiveBackTheParts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LogRules.ParseSourceId(LogRules.SourceId(LogSourceKind.Node, "dc1", "pve-1")), Is.EqualTo((LogSourceKind.Node, "dc1", "pve-1", 0)));
                Assert.That(LogRules.ParseSourceId(LogRules.SourceId(LogSourceKind.Vm, "dc1", "", 101)), Is.EqualTo((LogSourceKind.Vm, "dc1", "", 101)));
                Assert.That(LogRules.ParseSourceId(LogRules.SourceId(LogSourceKind.Container, "dc1", "nginx", 105)), Is.EqualTo((LogSourceKind.Container, "dc1", "nginx", 105)));
                Assert.That(LogRules.ParseSourceId("v|dc1|abc"), Is.Null);
                Assert.That(LogRules.ParseSourceId("x"), Is.Null);
            });
        }

        void ParseDocker_WhenNanosecondTimestamps_ShouldReadThem()
        {
            var entries = LogRules.ParseDocker("2026-11-01T13:31:40.123456789Z connect() failed (111: Connection refused)\nbad line\n", "nginx");

            Assert.Multiple(() =>
            {
                Assert.That(entries, Has.Count.EqualTo(1));
                Assert.That(entries[0].At, Is.EqualTo(new DateTimeOffset(2026, 11, 1, 13, 31, 40, TimeSpan.Zero).AddTicks(1234567)));
                Assert.That(entries[0].Level, Is.EqualTo(LogLineLevel.Error));
                Assert.That(entries[0].Host, Is.EqualTo("nginx"));
            });
        }

        void ParseSearch_WhenFieldsAndQuotes_ShouldSplitThem()
        {
            var search = LogRules.ParseSearch("\"Connection refused\" source:nginx niveau:erreur hôte:pve-1 foo:bar");

            Assert.Multiple(() =>
            {
                Assert.That(search.Terms, Is.EqualTo(new[] { "Connection refused", "foo:bar" }));
                Assert.That(search.Sources, Is.EqualTo(new[] { "nginx" }));
                Assert.That(search.Levels, Is.EqualTo(new[] { LogLineLevel.Error }));
                Assert.That(search.Hosts, Is.EqualTo(new[] { "pve-1" }));
            });
        }

        void Histogram_WhenLinesSpreadOverThePeriod_ShouldCountPerBucket()
        {
            var from = _Now.AddHours(-24);
            var buckets = LogRules.Histogram([from, from.AddMinutes(30), _Now, _Now.AddHours(1)], from, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(buckets, Has.Count.EqualTo(LogRules.Buckets));
                Assert.That(buckets[0].Count, Is.EqualTo(2));
                Assert.That(buckets[^1].Count, Is.EqualTo(1));
            });
        }

        void Group_WhenIdenticalLinesFollowInASource_ShouldMergeThem()
        {
            LogEntry At(int minute, string text) => new(_Now.AddMinutes(minute), "h", LogLineLevel.Error, text);
            var groups = LogRules.Group([("a", At(-30, "x")), ("a", At(-20, "x")), ("a", At(-10, "y")), ("a", At(-5, "x")), ("b", At(-25, "x"))]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => (g.SourceId, g.Message, g.Count)),
                    Is.EqualTo(new[] { ("a", "x", 1), ("a", "y", 1), ("a", "x", 2), ("b", "x", 1) }));
                Assert.That(groups[2].At, Is.EqualTo(_Now.AddMinutes(-20)));
            });
        }

        // PO's choice: sources merged by time; within the same second, the last written on top.
        void Group_WhenSourcesInterleaveAndShareASecond_ShouldSortNewestFirstAndLastWrittenFirst()
        {
            LogEntry At(int second, string text) => new(_Now.AddSeconds(second), "h", LogLineLevel.Error, text);
            var groups = LogRules.Group([("n1", At(-30, "a1")), ("n1", At(-10, "a2")), ("n1", At(-10, "a3")), ("n1", At(-10, "a4")), ("n2", At(-20, "b1")), ("n2", At(-5, "b2"))]);

            Assert.That(groups.Select(g => g.Message), Is.EqualTo(new[] { "b2", "a4", "a3", "a2", "b1", "a1" }));
        }

        // 24 h requested, last 500 lines of a chatty node = 4 min; the page says so. "Read at" = the oldest reading reused.
        void CutFrom_WhenASourceHitsItsLineLimit_ShouldGiveItsFirstTimeAndReadAtTheOldestKept()
        {
            LogEntry At(int minute) => new(_Now.AddMinutes(minute), "h", LogLineLevel.Info, "x");
            IReadOnlyList<LogEntry> full = [At(-4), At(-2), At(-1)], quiet = [At(-600)], busier = [At(-9), At(-3), At(-1)];
            var from = _Now.AddHours(-24);

            Assert.Multiple(() =>
            {
                Assert.That(LogRules.CutFrom([full, quiet, busier], 3, from), Is.EqualTo(_Now.AddMinutes(-4)), "la coupure la plus récente l'emporte");
                Assert.That(LogRules.CutFrom([full, quiet], 4, from), Is.Null, "aucune source à sa limite : toute la période");
                Assert.That(LogRules.CutFrom([full], 3, _Now.AddMinutes(-3)), Is.Null, "coupure avant le début de la période : rien à dire");
                Assert.That(LogRules.ReadAt(_Now, [null, _Now.AddSeconds(-90), _Now.AddSeconds(-30)]), Is.EqualTo(_Now.AddSeconds(-90)));
                Assert.That(LogRules.ReadAt(_Now, [null]), Is.EqualTo(_Now));
            });
        }

        void Matches_WhenAllTermsAndFieldsMatch_ShouldBeTrue()
        {
            var entry = new LogEntry(_Now, "pve-1", LogLineLevel.Error, "connect() failed (111: Connection refused)");

            Assert.Multiple(() =>
            {
                Assert.That(LogRules.Matches(LogRules.ParseSearch("connection REFUSED source:web"), entry, "web / nginx"), Is.True);
                Assert.That(LogRules.Matches(LogRules.ParseSearch("refused niveau:info"), entry, "web / nginx"), Is.False);
                Assert.That(LogRules.Matches(LogRules.ParseSearch("timeout"), entry, "web / nginx"), Is.False);
            });
        }

        void Context_WhenLineFound_ShouldGiveTheLinesAround()
        {
            var entries = Enumerable.Range(0, 50).Select(i => new LogEntry(_Now.AddSeconds(i), "h", LogLineLevel.Info, $"line {i}")).ToList();

            var context = LogRules.Context(entries, _Now.AddSeconds(10), "line 10", 3);

            Assert.Multiple(() =>
            {
                Assert.That(context.Select(e => e.Message), Is.EqualTo(new[] { "line 7", "line 8", "line 9", "line 10", "line 11", "line 12", "line 13" }));
                Assert.That(LogRules.Context(entries, _Now, "missing"), Is.Empty);
            });
        }

        void Top_WhenKeysRepeat_ShouldRankThemByCount()
        {
            var top = LogRules.Top([("a", "A"), ("b", "B"), ("b", "B"), ("c", "C"), ("d", "D"), ("e", "E"), ("f", "F")]);

            Assert.Multiple(() =>
            {
                Assert.That(top, Has.Count.EqualTo(LogRules.TopCount));
                Assert.That(top[0], Is.EqualTo(new LogTopDto("b", "B", 2)));
            });
        }

        void Disambiguate_WhenNamesAreUnique_ShouldKeepThemAndNotConfuseKinds()
        {
            var sources = new List<LogSourceDto>
            {
                new() { Id = "n|dc|pve1", Kind = LogSourceKind.Node, DatacenterId = "dc", DatacenterName = "Labo", Name = "pve1" },
                Vm(101, "pve1", "pve1")
            };

            Assert.That(LogRules.Disambiguate(sources).Select(s => s.Name), Is.EqualTo(new[] { "pve1", "pve1" }));
        }

        void TailStart_WhenTotalExceedsLines_ShouldSkipTheOldest() =>
            Assert.Multiple(() =>
            {
                Assert.That(LogRules.TailStart(1200, 500), Is.EqualTo(700));
                Assert.That(LogRules.TailStart(500, 500), Is.Null);
                Assert.That(LogRules.LoweredFrom(66, 41), Is.EqualTo(66), "un total qui baisse est dit");
                Assert.That(LogRules.LoweredFrom(41, 66), Is.Null);
                Assert.That(LogRules.LoweredFrom(null, 9), Is.Null);
                var lines = new[]
                {
                    new LogLineDto { At = DateTimeOffset.UnixEpoch, SourceId = "a", Host = "pve1", Message = "disk full", Level = LogLineLevel.Error },
                    new LogLineDto { At = DateTimeOffset.UnixEpoch, SourceId = "a", Host = "pve1", Message = "login ok", Level = LogLineLevel.Info }
                };
                Assert.That(LogRules.FilterLines(lines, LogRules.ParseSearch("disk"), id => id), Is.EqualTo(new[] { lines[0] }), "filtre à la frappe sur les lignes lues");
                Assert.That(LogRules.FilterLines(lines, LogRules.ParseSearch(""), id => id), Has.Count.EqualTo(2));
                Assert.That(LogRules.TailStart(0, 500), Is.Null);
            });

        void ParseText_WhenDateIsAfterNow_ShouldTakeThePreviousYear()
        {
            var entries = LogRules.ParseText("Dec 31 23:59:00 pve-1 cron[1]: done", _Now, TimeSpan.Zero);

            Assert.That(entries[0].At.Year, Is.EqualTo(2025));
        }

        void ParseText_WhenLevelIsForced_ShouldKeepIt()
        {
            var entries = LogRules.ParseText("Nov 01 10:00:00 vm kernel: something", _Now, TimeSpan.Zero, LogLineLevel.Error);

            Assert.That(entries[0].Level, Is.EqualTo(LogLineLevel.Error));
        }

        void PatternOf_WhenLineHasAddressesAndAccounts_ShouldReplaceThemByStars() =>
            Assert.That(LogRules.PatternOf("pvedaemon[1423]: authentication failure; rhost=172.22.0.14 user=admin@pam msg=Authentication failure"),
                Is.EqualTo("authentication failure; rhost=* user=* msg=Authentication failure"));

        void LevelOf_WhenPlainMessage_ShouldBeInfo() =>
            Assert.That(LogRules.LevelOf("systemd[1]: Started Daily apt upgrade."), Is.EqualTo(LogLineLevel.Info));

        void PatternOf_WhenNumbersFollow_ShouldKeepOneStar() =>
            Assert.That(LogRules.PatternOf("connect() failed (111: Connection refused) upstream 172.18.0.4 8080"), Is.EqualTo("connect() failed *: Connection refused) upstream *"));
    }

    private static LogSourceDto Vm(int id, string name, string node) => new()
    {
        Id = LogRules.SourceId(LogSourceKind.Vm, "dc", "", id), Kind = LogSourceKind.Vm, DatacenterId = "dc", DatacenterName = "Labo", Name = name, Node = node
    };
}
