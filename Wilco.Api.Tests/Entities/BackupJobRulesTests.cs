using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Scheduled task that covers a VM, preselected storage that follows from it, and likely PBS refusal (different user).</summary>
[TestFixture]
public sealed class BackupJobRulesTests
{
    private static BackupJobInfo Job(string id = "backup-1", bool enabled = true, string? storage = "pbs", bool all = false, int[]? vmIds = null,
        int[]? excluded = null, string? pool = null, string? node = null) =>
        new(id, enabled, storage, all, vmIds ?? [], excluded ?? [], pool, node);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UnreadableId_WhenAPieceIsNotAnId_ShouldNameIt", UnreadableId_WhenAPieceIsNotAnId_ShouldNameIt),
            ("Schedule_WhenProxmoxCalendarEvent_ShouldReadAsWords", Schedule_WhenProxmoxCalendarEvent_ShouldReadAsWords),
            ("OwnerWarning_WhenTokenOfJobUserOrOtherDatastore_ShouldNotWarn", OwnerWarning_WhenTokenOfJobUserOrOtherDatastore_ShouldNotWarn),
            ("Covers_WhenTheJobHasNoStorage_ShouldStillCoverTheVm", Covers_WhenTheJobHasNoStorage_ShouldStillCoverTheVm),
            ("Covers_WhenAllExceptExcluded_ShouldSkipExcludedVm", Covers_WhenAllExceptExcluded_ShouldSkipExcludedVm),
            ("Covers_WhenPoolSelection_ShouldMatchGuestPool", Covers_WhenPoolSelection_ShouldMatchGuestPool),
            ("Covers_WhenDisabledOrOtherNode_ShouldBeFalse", Covers_WhenDisabledOrOtherNode_ShouldBeFalse),
            ("OwnerWarning_WhenSameDatastoreOtherUser_ShouldWarn", OwnerWarning_WhenSameDatastoreOtherUser_ShouldWarn),
            ("Choose_WhenScheduledStorageAvailable_ShouldPreferItOverDatacenterDefault", Choose_WhenScheduledStorageAvailable_ShouldPreferItOverDatacenterDefault),
            ("Choose_WhenScheduledStorageNotOnNode_ShouldFallBackToDatacenterDefault", Choose_WhenScheduledStorageNotOnNode_ShouldFallBackToDatacenterDefault),
            ("Covering_WhenSeveralJobs_ShouldPickFirstCoveringById", Covering_WhenSeveralJobs_ShouldPickFirstCoveringById),
            ("ParseIds_WhenCommaOrSpaceSeparated_ShouldReadEveryId", ParseIds_WhenCommaOrSpaceSeparated_ShouldReadEveryId),
            ("Covers_WhenVmInList_ShouldBeTrue", Covers_WhenVmInList_ShouldBeTrue));

        void UnreadableId_WhenAPieceIsNotAnId_ShouldNameIt()
        {
            var fautes = new List<string>();
            foreach (var (list, expected) in UnreadableId_WhenAPieceIsNotAnId_ShouldNameItCases)
            {
                try { Check(list, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({list}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? list, string? expected)
            {
                Assert.That(BackupJobRules.UnreadableId(list), Is.EqualTo(expected));
            }
        }

        void Schedule_WhenProxmoxCalendarEvent_ShouldReadAsWords()
        {
            var fautes = new List<string>();
            foreach (var (schedule, expected) in Schedule_WhenProxmoxCalendarEvent_ShouldReadAsWordsCases)
            {
                try { Check(schedule, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({schedule}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? schedule, string expected)
            {
                Assert.That(BackupJobRules.Schedule(schedule), Is.EqualTo(expected));
            }
        }

        void OwnerWarning_WhenTokenOfJobUserOrOtherDatastore_ShouldNotWarn()
        {
            var job = new PbsStorageTarget("pbs-backup", "10.0.0.9", "backups", "", "bkp@pbs");
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.OwnerWarning(new PbsStorageTarget("pbs-2", "10.0.0.9", "backups", null, "bkp@pbs"), job), Is.Null);
                Assert.That(BackupJobRules.OwnerWarning(new PbsStorageTarget("pbs-3", "10.0.0.9", "archives", null, "root@pam"), job), Is.Null);
                Assert.That(BackupJobRules.OwnerWarning(job, job), Is.Null);
            });
        }

        // <summary>A task without a storage writes to the default storage, it protects the VM.</summary>
        void Covers_WhenTheJobHasNoStorage_ShouldStillCoverTheVm() =>
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.Covers(Job(storage: null, vmIds: [100]), 100, "pve1", null), Is.True);
                Assert.That(BackupJobRules.Covering([Job("a", storage: null, all: true)], 100, "pve1", null)?.Id, Is.EqualTo("a"));
                Assert.That(BackupJobRules.Covering([Job("a", storage: " ", all: true), Job("b", storage: "pbs", vmIds: [100])], 100, "pve1", null)?.Storage,
                    Is.EqualTo("pbs"), "la tâche qui nomme son stockage présélectionne celui de la sauvegarde manuelle");
            });

        void Covers_WhenAllExceptExcluded_ShouldSkipExcludedVm()
        {
            var job = Job(all: true, excluded: [106]);
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.Covers(job, 106, "pve1", null), Is.False);
                Assert.That(BackupJobRules.Covers(job, 107, "pve1", null), Is.True);
            });
        }

        void Covers_WhenPoolSelection_ShouldMatchGuestPool()
        {
            var job = Job(pool: "clients");
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.Covers(job, 100, "pve1", "clients"), Is.True);
                Assert.That(BackupJobRules.Covers(job, 100, "pve1", "labo"), Is.False);
            });
        }

        void Covers_WhenDisabledOrOtherNode_ShouldBeFalse() =>
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.Covers(Job(enabled: false, all: true), 100, "pve1", null), Is.False);
                Assert.That(BackupJobRules.Covers(Job(all: true, node: "pve2"), 100, "pve1", null), Is.False);
            });

        void OwnerWarning_WhenSameDatastoreOtherUser_ShouldWarn()
        {
            var job = new PbsStorageTarget("pbs-backup", "10.0.0.9", "backups", "pve-metz", "adminpbs@pbs");
            var chosen = new PbsStorageTarget("pbs-admin", "10.0.0.9", "backups", "pve-metz/", "admin@pbs");
            Assert.That(BackupJobRules.OwnerWarning(chosen, job), Does.Contain("adminpbs@pbs").And.Contain("admin@pbs"));
        }

        void Choose_WhenScheduledStorageAvailable_ShouldPreferItOverDatacenterDefault()
        {
            BackupStorageDto[] storages = [new() { Storage = "local", Type = "dir" }, new() { Storage = "pbs", Type = "pbs" }];
            Assert.That(BackupStorageChooser.Choose(storages, "local", "pbs"), Is.EqualTo(("pbs", BackupDefaultSource.ScheduledJob)));
        }

        void Choose_WhenScheduledStorageNotOnNode_ShouldFallBackToDatacenterDefault()
        {
            BackupStorageDto[] storages = [new() { Storage = "local", Type = "dir" }];
            Assert.That(BackupStorageChooser.Choose(storages, "local", "pbs"), Is.EqualTo(("local", BackupDefaultSource.Datacenter)));
        }

        void Covering_WhenSeveralJobs_ShouldPickFirstCoveringById() =>
            Assert.That(BackupJobRules.Covering([Job("b", storage: "nfs", all: true), Job("a", storage: "pbs", vmIds: [5])], 100, "pve1", null)?.Storage,
                Is.EqualTo("nfs"));

        void ParseIds_WhenCommaOrSpaceSeparated_ShouldReadEveryId() =>
            Assert.That(BackupJobRules.ParseIds("100,101 102, x"), Is.EqualTo(new[] { 100, 101, 102 }));

        void Covers_WhenVmInList_ShouldBeTrue() =>
            Assert.That(BackupJobRules.Covers(Job(vmIds: [100, 106]), 106, "pve1", null), Is.True);
    }

    private static readonly (string? list, string? expected)[] UnreadableId_WhenAPieceIsNotAnId_ShouldNameItCases =
    [
        ("105, 1o9", "1o9"),
        ("105;abc 110", "abc"),
        ("-5", "-5"),
        ("105, 110", null),
        ("", null),
        (null, null),
    ];

    private static readonly (string? schedule, string expected)[] Schedule_WhenProxmoxCalendarEvent_ShouldReadAsWordsCases =
    [
        ("01:00", "chaque nuit à 1 h"),
        ("02:30", "chaque nuit à 2 h 30"),
        ("12:15", "chaque jour à 12 h 15"),
        ("21:00", "chaque soir à 21 h"),
        ("daily", "chaque nuit à 0 h"),
        ("sat 03:00", "le samedi à 3 h"),
        ("sun", "le dimanche à 0 h"),
        ("mon..fri 02:30", "du lundi au vendredi à 2 h 30"),
        ("mon,wed,fri 22:00", "lundi, mercredi, vendredi à 22 h"),
        ("*-*-01 03:00", "le 1er de chaque mois à 3 h"),
        ("*-*-15 03:30", "le 15 de chaque mois à 3 h 30"),
        ("*-*-1/2 02:00", "tous les 2 jours à 2 h"),
        ("*-01-01 04:00", "le 1er janvier à 4 h"),
        ("*-*-40 04:00", "*-*-40 04:00"),
        ("*-13-01 04:00", "*-13-01 04:00"),
        ("hourly", "hourly"),
        (null, ""),
    ];
}
