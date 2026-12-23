using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Show the list" of the PBS prune: groups of the simulation, search, CSV.</summary>
[TestFixture]
public sealed class PbsPruneListRulesTests
{
    private static readonly TimeZoneInfo _Utc = TimeZoneInfo.Utc;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Simulate_WhenARetentionRemovesBackups_ShouldListEachGroupWithItsTimesAndItsProtectedKept", Simulate_WhenARetentionRemovesBackups_ShouldListEachGroupWithItsTimesAndItsProtectedKept),
            ("Filter_WhenSearching_ShouldMatchNameGroupOrNamespace", Filter_WhenSearching_ShouldMatchNameGroupOrNamespace),
            ("Csv_WhenExported_ShouldWriteOneLinePerRemovedBackup", Csv_WhenExported_ShouldWriteOneLinePerRemovedBackup));

        void Simulate_WhenARetentionRemovesBackups_ShouldListEachGroupWithItsTimesAndItsProtectedKept()
        {
            var day = 86_400L;
            var snapshots = new[]
            {
                new PbsPruneSnapshot("", "vm", "101", 10 * day, 100, false, Comment: "dev-web-01"),
                new PbsPruneSnapshot("", "vm", "101", 9 * day, 100, false),
                new PbsPruneSnapshot("", "vm", "101", 8 * day, 100, true),
                new PbsPruneSnapshot("", "vm", "101", 7 * day, 100, false),
                new PbsPruneSnapshot("", "ct", "200", 10 * day, 50, false)
            };
            var job = new PbsRetention { Store = "backups", KeepLast = 1 };

            var simulation = PbsPruneSimulator.Simulate(snapshots, [job], "backups", null, _Utc);

            var group = simulation.Groups.Single();
            Assert.Multiple(() =>
            {
                Assert.That(simulation.GroupCount, Is.EqualTo(1));
                Assert.That(group.Group, Is.EqualTo("vm/101"));
                Assert.That(group.Name, Is.EqualTo("dev-web-01"));
                Assert.That(group.Removed, Is.EqualTo(new[] { 9 * day, 7 * day }));
                Assert.That(group.RemovedSize, Is.EqualTo(200));
                Assert.That(group.ProtectedKept, Is.EqualTo(1));
            });
        }

        void Filter_WhenSearching_ShouldMatchNameGroupOrNamespace()
        {
            PbsPruneGroupDto[] groups =
            [
                new() { BackupType = "vm", BackupId = "101", Name = "dev-web-01" },
                new() { BackupType = "ct", BackupId = "200", Namespace = "pve-lyon" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(PbsPruneListRules.Filter(groups, "WEB").Single().BackupId, Is.EqualTo("101"));
                Assert.That(PbsPruneListRules.Filter(groups, "ct/2").Single().BackupId, Is.EqualTo("200"));
                Assert.That(PbsPruneListRules.Filter(groups, "lyon").Single().BackupId, Is.EqualTo("200"));
                Assert.That(PbsPruneListRules.Filter(groups, " "), Has.Count.EqualTo(2));
            });
        }

        void Csv_WhenExported_ShouldWriteOneLinePerRemovedBackup()
        {
            PbsPruneGroupDto[] groups = [new() { BackupType = "vm", BackupId = "101", Name = "dev-web-01", Removed = [86_400, 0] }];

            var lines = PbsPruneListRules.Csv(groups).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Length.EqualTo(3));
                Assert.That(lines[1], Does.StartWith(";vm/101;dev-web-01;"));
            });
        }
    }
}
