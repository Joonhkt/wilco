using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PbsSheetRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TopGroups_WhenSeveralStores_ShouldSortBySizeAndSkipUnknown", TopGroups_WhenSeveralStores_ShouldSortBySizeAndSkipUnknown),
            ("JobsBadge_WhenAJobFailed_ShouldCountFailuresOnly", JobsBadge_WhenAJobFailed_ShouldCountFailuresOnly),
            ("Served_ShouldListEachDatacenterOnce", Served_ShouldListEachDatacenterOnce),
            ("Orphans_ShouldKeepGroupsWithoutAVm", Orphans_ShouldKeepGroupsWithoutAVm),
            ("Size_WhenSeveralSnapshots_ShouldBeTheLastBackupNotTheCumulativeTotal", Size_WhenSeveralSnapshots_ShouldBeTheLastBackupNotTheCumulativeTotal),
            ("PbsShell_ShouldOpenTheXtermConsoleOfThePbs", PbsShell_ShouldOpenTheXtermConsoleOfThePbs),
            ("""Join_ShouldReadLikeASentence (new string[0], "")""", () => Join_ShouldReadLikeASentence(Array.Empty<string>(), "")),
            ("""Join_ShouldReadLikeASentence (new[] { "Cobalt" }, "Cobalt")""", () => Join_ShouldReadLikeASentence(new[] { "Cobalt" }, "Cobalt")),
            ("""Join_ShouldReadLikeASentence (new[] { "Cobalt", "Orion" }, "Cobalt et Orion")""", () => Join_ShouldReadLikeASentence(new[] { "Cobalt", "Orion" }, "Cobalt et Orion")),
            ("""Join_ShouldReadLikeASentence (new[] { "Cobalt", "Lyon", "Orion" }, "Cobalt, Lyon et Orion")""", () => Join_ShouldReadLikeASentence(new[] { "Cobalt", "Lyon", "Orion" }, "Cobalt, Lyon et Orion")));

        void TopGroups_WhenSeveralStores_ShouldSortBySizeAndSkipUnknown()
        {
            var backups = Content("backups", Group("100", 400), Group("101", null), Group("102", 50));
            var archive = Content("archive", Group("200", 900));

            var top = PbsSheetRules.TopGroups([backups, archive], 2);

            Assert.Multiple(() =>
            {
                Assert.That(top.Select(t => t.Group.BackupId), Is.EqualTo(new[] { "200", "100" }));
                Assert.That(top[0].Store, Is.EqualTo("archive"));
            });
        }

        void JobsBadge_WhenAJobFailed_ShouldCountFailuresOnly()
        {
            PbsJobDto[] jobs = [new() { Id = "a", Type = "gc", LastRunState = "OK" }, new() { Id = "b", Type = "sync", LastRunState = "remote unreachable" }];
            Assert.Multiple(() =>
            {
                Assert.That(PbsSheetRules.JobsBadge(jobs), Is.EqualTo((1, true)));
                Assert.That(PbsSheetRules.JobsBadge([jobs[0]]), Is.EqualTo((1, false)));
                Assert.That(PbsSheetRules.JobsBadge([]), Is.Null);
            });
        }

        void Served_ShouldListEachDatacenterOnce()
        {
            PbsWriterDto[] writers =
            [
                new() { DatacenterId = "b", DatacenterName = "Orion", Storage = "s1", Datastore = "backups" },
                new() { DatacenterId = "a", DatacenterName = "Cobalt", Storage = "s2", Datastore = "backups" },
                new() { DatacenterId = "a", DatacenterName = "Cobalt", Storage = "s3", Datastore = "archive" }
            ];
            Assert.That(PbsSheetRules.Served(writers), Is.EqualTo(new[] { "Cobalt", "Orion" }));
        }

        void Orphans_ShouldKeepGroupsWithoutAVm()
        {
            var alive = Group("100", 1) with { Match = new PbsGuestMatchDto { Kind = PbsMatchKind.Matched } };
            Assert.That(PbsSheetRules.Orphans(Content("backups", alive, Group("999", 1))).Select(g => g.BackupId), Is.EqualTo(new[] { "999" }));
        }

        void Size_WhenSeveralSnapshots_ShouldBeTheLastBackupNotTheCumulativeTotal() =>
            Assert.That(PbsSheetRules.Size(Group("1", 40) with { TotalSize = 360 }), Is.EqualTo(40));

        void PbsShell_ShouldOpenTheXtermConsoleOfThePbs() =>
            Assert.That(WebLinks.PbsShell("https://172.21.3.20:8007/"), Is.EqualTo("https://172.21.3.20:8007/?console=shell&xtermjs=1&node=localhost"));

        void Join_ShouldReadLikeASentence(string[] names, string expected) => Assert.That(PbsSheetRules.Join(names), Is.EqualTo(expected));
    }

    private static PbsGroupDto Group(string id, long? total) => new() { BackupType = "vm", BackupId = id, LastSize = total, TotalSize = total * 9 };

    private static PbsDatastoreContentDto Content(string store, params PbsGroupDto[] groups) => new() { Store = store, Groups = groups };
}
