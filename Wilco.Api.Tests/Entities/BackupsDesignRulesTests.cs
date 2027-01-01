using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Backups: restore from PBS › Content, prune simulation, VMs not covered.</summary>
[TestFixture]
public sealed class BackupsDesignRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Simulate_WhenJobsCoverNamespaces_ShouldCountRemovedSnapshotsAndEstimateTheFreedSpace", Simulate_WhenJobsCoverNamespaces_ShouldCountRemovedSnapshotsAndEstimateTheFreedSpace),
            ("Uncovered_WhenJobsTakeSomeVms_ShouldListTheOthersWithoutTemplatesNorTestVms", Uncovered_WhenJobsTakeSomeVms_ShouldListTheOthersWithoutTemplatesNorTestVms),
            ("Target_WhenSeveralJobs_ShouldPreferTheLargestListOfAllNodes", Target_WhenSeveralJobs_ShouldPreferTheLargestListOfAllNodes),
            ("Writers_WhenSeveralDatacentersWrite_ShouldKeepOneActivePerDatacenterOfThisNamespacePreferredFirst", Writers_WhenSeveralDatacentersWrite_ShouldKeepOneActivePerDatacenterOfThisNamespacePreferredFirst),
            ("Removed_WhenTheNewestBackupIsUnfinished_ShouldKeepItOutsideTheRulesAndRemoveOlderUnfinishedOnes", Removed_WhenTheNewestBackupIsUnfinished_ShouldKeepItOutsideTheRulesAndRemoveOlderUnfinishedOnes),
            ("Removed_WhenKeepDailyIsTwo_ShouldKeepTheNewestOfEachOfTheTwoLastDays", Removed_WhenKeepDailyIsTwo_ShouldKeepTheNewestOfEachOfTheTwoLastDays),
            ("CanRestoreToNew_WhenTheDatastoreIsShared_ShouldAskTheMachineOnlyIfItIsTheSameOne", CanRestoreToNew_WhenTheDatastoreIsShared_ShouldAskTheMachineOnlyIfItIsTheSameOne),
            ("WithGuests_WhenAddingToAListOrToAllButSome_ShouldChangeOnlyTheSelection", WithGuests_WhenAddingToAListOrToAllButSome_ShouldChangeOnlyTheSelection),
            ("CanRestoreToNew_WhenTheOriginIsOutOfReach_ShouldRefuseEvenWithTheCreation", CanRestoreToNew_WhenTheOriginIsOutOfReach_ShouldRefuseEvenWithTheCreation),
            ("Removed_WhenKeepLastThenWeekly_ShouldCountWeeksAlreadyKeptAndNeverRemoveAProtectedOne", Removed_WhenKeepLastThenWeekly_ShouldCountWeeksAlreadyKeptAndNeverRemoveAProtectedOne),
            ("VolId_WhenSnapshotTimeHasAnOffset_ShouldUseUtcWithoutFraction", VolId_WhenSnapshotTimeHasAnOffset_ShouldUseUtcWithoutFraction),
            ("""Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked ("compta2", "eval-", true)""", () => Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked("compta2", "eval-", true)),
            ("""Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked ("eval-test-1", "eval-", false)""", () => Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked("eval-test-1", "eval-", false)),
            ("""Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked ("EVAL-x", "eval-", false)""", () => Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked("EVAL-x", "eval-", false)),
            ("""Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked ("eval-test-1", "", true)""", () => Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked("eval-test-1", "", true)),
            ("""IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName ("compta2", "compta2", true)""", () => IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName("compta2", "compta2", true)),
            ("""IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName ("Compta2", "compta2", true)""", () => IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName("Compta2", "compta2", true)),
            ("""IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName ("autre-vm", "compta2", false)""", () => IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName("autre-vm", "compta2", false)),
            ("""IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName ("compta2", "", false)""", () => IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName("compta2", "", false)),
            ("""GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored ("vm", GuestType.Qemu)""", () => GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored("vm", GuestType.Qemu)),
            ("""GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored ("ct", GuestType.Lxc)""", () => GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored("ct", GuestType.Lxc)),
            ("""GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored ("host", null)""", () => GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored("host", null)),
            ("Validate_WhenTheRequestIsComplete_ShouldAccept", Validate_WhenTheRequestIsComplete_ShouldAccept),
            ("Validate_WhenTheBackupIsAHost_ShouldRefuse", Validate_WhenTheBackupIsAHost_ShouldRefuse),
            ("Validate_WhenTheNewVmIdIsOutOfRange_ShouldRefuse", Validate_WhenTheNewVmIdIsOutOfRange_ShouldRefuse),
            ("Validate_WhenTheNewNameIsInvalid_ShouldRefuse", Validate_WhenTheNewNameIsInvalid_ShouldRefuse),
            ("""BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots ("boot: order=scsi0\nname: compta2\nmemory: 4096\n", "compta2")""", () => BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots("boot: order=scsi0\nname: compta2\nmemory: 4096\n", "compta2")),
            ("""BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots ("arch: amd64\nhostname: web-ct\n", "web-ct")""", () => BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots("arch: amd64\nhostname: web-ct\n", "web-ct")),
            ("""BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots ("memory: 2048\n[snap1]\nname: ancien\n", "")""", () => BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots("memory: 2048\n[snap1]\nname: ancien\n", "")),
            ("""BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots (null, "")""", () => BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots(null, "")),
            ("IsSameMachine_WhenNoMachineHoldsTheNumber_ShouldRefuse", IsSameMachine_WhenNoMachineHoldsTheNumber_ShouldRefuse),
            ("ProposedName_WhenRestoring_ShouldTakeItsOwnNameThenTheKnownOneThenItsNumber", ProposedName_WhenRestoring_ShouldTakeItsOwnNameThenTheKnownOneThenItsNumber),
            ("KeyRefuses_WhenTheStorageHasAKeyAndTheBackupIsInClear_ShouldRefuseOnlyThatCase", KeyRefuses_WhenTheStorageHasAKeyAndTheBackupIsInClear_ShouldRefuseOnlyThatCase),
            ("TempStorageForm_WhenBuilt_ShouldCopyTheServerWithoutTheKeyOnTheNodeOnly", TempStorageForm_WhenBuilt_ShouldCopyTheServerWithoutTheKeyOnTheNodeOnly),
            ("TempStorage_WhenNamed_ShouldCarryTheVmNumberAndRewriteTheVolume", TempStorage_WhenNamed_ShouldCarryTheVmNumberAndRewriteTheVolume),
            ("IsHalfRestored_WhenARestoreFailed_ShouldOnlyTakeItsOwnVmLockedCreate", IsHalfRestored_WhenARestoreFailed_ShouldOnlyTakeItsOwnVmLockedCreate),
            ("IsOwnRestore_WhenAnotherTaskTookTheNumber_ShouldNotBeOwn", IsOwnRestore_WhenAnotherTaskTookTheNumber_ShouldNotBeOwn),
            ("Removed_WhenTheRetentionKeepsNothing_ShouldRemoveNothing", Removed_WhenTheRetentionKeepsNothing_ShouldRemoveNothing),
            ("""Covers_WhenNamespaceAndDepth_ShouldFollowPbs ("", null, "pve-paris/sub", true)""", () => Covers_WhenNamespaceAndDepth_ShouldFollowPbs("", null, "pve-paris/sub", true)),
            ("""Covers_WhenNamespaceAndDepth_ShouldFollowPbs ("pve-paris", 0, "pve-paris/sub", false)""", () => Covers_WhenNamespaceAndDepth_ShouldFollowPbs("pve-paris", 0, "pve-paris/sub", false)),
            ("""Covers_WhenNamespaceAndDepth_ShouldFollowPbs ("pve-paris", 1, "pve-paris/sub", true)""", () => Covers_WhenNamespaceAndDepth_ShouldFollowPbs("pve-paris", 1, "pve-paris/sub", true)),
            ("""Covers_WhenNamespaceAndDepth_ShouldFollowPbs ("pve-paris", null, "pve-lyon", false)""", () => Covers_WhenNamespaceAndDepth_ShouldFollowPbs("pve-paris", null, "pve-lyon", false)));

        void Simulate_WhenJobsCoverNamespaces_ShouldCountRemovedSnapshotsAndEstimateTheFreedSpace()
        {
            var day = new DateTimeOffset(2026, 10, 18, 2, 0, 0, TimeSpan.Zero);
            PbsPruneSnapshot[] snapshots =
            [
                Snap(day, ns: "pve-paris", size: 100), Snap(day.AddDays(-1), ns: "pve-paris", size: 100), Snap(day.AddDays(-2), ns: "pve-paris", size: 100),
                Snap(day, ns: "pve-lyon", size: 50), Snap(day.AddDays(-1), ns: "pve-lyon", size: 50)
            ];
            PbsRetention[] jobs =
            [
                Retention(keepLast: 1) with { Ns = "pve-paris", MaxDepth = 0 },
                Retention(keepLast: 1) with { Ns = "pve-lyon", Disabled = true },
                Retention(keepLast: 1) with { Store = "archive" }
            ];

            var simulation = PbsPruneSimulator.Simulate(snapshots, jobs, "backups", 4, TimeZoneInfo.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(simulation.RemovedCount, Is.EqualTo(2), "le namespace de Lyon : job désactivé, rien");
                Assert.That(simulation.GroupCount, Is.EqualTo(1));
                Assert.That(simulation.RemovedSize, Is.EqualTo(200));
                Assert.That(simulation.EstimatedFreed, Is.EqualTo(50), "taille retirée ÷ déduplication");
                Assert.That(simulation.Retentions, Has.Count.EqualTo(1));
            });
        }

        // --- VM non couvertes (n° 34) ---
        void Uncovered_WhenJobsTakeSomeVms_ShouldListTheOthersWithoutTemplatesNorTestVms()
        {
            GuestSummary[] guests =
            [
                Guest(100, "web-01", "pve1"), Guest(101, "sql-old", "pve2"), Guest(102, "compta2", "pve1", pool: "acme"),
                Guest(103, "eval-test-1", "pve2"), Guest(104, "web-02", "pve1"), Guest(9000, "tpl-debian", "pve1", template: true)
            ];
            BackupJobDto[] jobs =
            [
                new() { Id = "nuit", Selection = BackupSelection.VmIds, VmIds = [100] },
                new() { Id = "clients", Selection = BackupSelection.Pool, Pool = "acme" },
                new() { Id = "pve2", Selection = BackupSelection.All, Node = "pve2", Excluded = [103] },
                new() { Id = "off", Enabled = false, Selection = BackupSelection.All }
            ];

            Assert.That(BackupCoverageRules.Uncovered(guests, jobs, null, ["eval-"]).Select(g => g.Name), Is.EqualTo(new[] { "web-02" }),
                "eval-test-1 : VM de test, sans alarme sur sa fiche");
        }

        void Target_WhenSeveralJobs_ShouldPreferTheLargestListOfAllNodes()
        {
            BackupJobDto[] jobs =
            [
                new() { Id = "petit", Selection = BackupSelection.VmIds, VmIds = [1] },
                new() { Id = "nuit", Selection = BackupSelection.VmIds, VmIds = [1, 2, 3] },
                new() { Id = "noeud", Selection = BackupSelection.VmIds, VmIds = [1, 2, 3, 4], Node = "pve1" },
                new() { Id = "pool", Selection = BackupSelection.Pool, Pool = "acme" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(BackupCoverageRules.Target(jobs)?.Id, Is.EqualTo("nuit"));
                Assert.That(BackupCoverageRules.Target([jobs[3]]), Is.Null, "un pool ne s'étend pas d'ici");
            });
        }

        void Writers_WhenSeveralDatacentersWrite_ShouldKeepOneActivePerDatacenterOfThisNamespacePreferredFirst()
        {
            PbsWriterDto[] writers =
            [
                Writer("lyon", "Lyon", "pbs-lyon", "backups", "pve-lyon"),
                Writer("paris", "Paris", "pbs", "backups", "pve-paris"),
                Writer("paris", "Paris", "pbs2", "backups", "pve-paris"),
                Writer("paris", "Paris", "old", "backups", "pve-paris") with { Disabled = true },
                Writer("metz", "Metz", "pbs-metz", "backups", "pve-metz"),
                Writer("paris", "Paris", "pbs-archive", "archive", "pve-paris")
            ];

            var kept = PbsRestoreRules.Writers(writers, "backups", "pve-paris", "paris");

            Assert.That(kept.Select(w => w.Storage), Is.EqualTo(new[] { "pbs" }));
            Assert.That(PbsRestoreRules.Writers(writers, "backups", "pve-lyon", "paris").Select(w => w.DatacenterId), Is.EqualTo(new[] { "lyon" }));
        }

        void Removed_WhenTheNewestBackupIsUnfinished_ShouldKeepItOutsideTheRulesAndRemoveOlderUnfinishedOnes()
        {
            // PBS keeps the most recent unfinished one (no manifest) outside the rules: the simulation counted it as any other (one removal too many).
            var day = new DateTimeOffset(2026, 10, 18, 2, 0, 0, TimeSpan.Zero);
            PbsPruneSnapshot[] group =
            [
                Snap(day.AddHours(1)) with { Finished = false }, Snap(day), Snap(day.AddDays(-1)), Snap(day.AddDays(-1).AddHours(-1)) with { Finished = false },
                Snap(day.AddDays(-2))
            ];

            var removed = PbsPruneSimulator.Removed(group, Retention(keepLast: 2), TimeZoneInfo.Utc);

            Assert.That(removed.Select(s => s.Time), Is.EquivalentTo(new[]
            {
                day.AddDays(-1).AddHours(-1).ToUnixTimeSeconds(), day.AddDays(-2).ToUnixTimeSeconds()
            }), "en cours gardée, les 2 finies les plus récentes gardées, l'ancienne inachevée et la 3e finie retirées");
        }

        // --- Prune simulation ---
        void Removed_WhenKeepDailyIsTwo_ShouldKeepTheNewestOfEachOfTheTwoLastDays()
        {
            var day = new DateTimeOffset(2026, 10, 18, 0, 0, 0, TimeSpan.Zero);
            PbsPruneSnapshot[] group =
            [
                Snap(day.AddHours(22)), Snap(day.AddHours(2)), Snap(day.AddDays(-1).AddHours(22)), Snap(day.AddDays(-1).AddHours(2)),
                Snap(day.AddDays(-2).AddHours(22))
            ];

            var removed = PbsPruneSimulator.Removed(group, Retention(keepDaily: 2), TimeZoneInfo.Utc);

            Assert.That(removed.Select(s => s.Time), Is.EquivalentTo(new[]
            {
                day.AddHours(2).ToUnixTimeSeconds(), day.AddDays(-1).AddHours(2).ToUnixTimeSeconds(), day.AddDays(-2).AddHours(22).ToUnixTimeSeconds()
            }));
        }

        void CanRestoreToNew_WhenTheDatastoreIsShared_ShouldAskTheMachineOnlyIfItIsTheSameOne()
        {
            var create = AccessScope.Of([new AccessGrant(Capabilities.VmCreate, ScopeType.Datacenter, "paris", null)], Capabilities.VmCreate);
            var dcBackups = AccessScope.Of([new AccessGrant(Capabilities.VmBackups, ScopeType.Datacenter, "paris", null)], Capabilities.VmBackups);
            var allBackups = AccessScope.Of([new AccessGrant(Capabilities.VmBackups, ScopeType.All, null, null)], Capabilities.VmBackups);

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, dcBackups, "paris", Guest(104, null), true), Is.True, "même machine, droit sur elle");
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, dcBackups, "paris", null, true), Is.False, "peut venir d'un autre DC");
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, allBackups, "paris", null, true), Is.True, "Sauvegardes sur tout");
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, dcBackups, "paris", null, false), Is.True, "datastore du seul DC");
            });
        }

        void WithGuests_WhenAddingToAListOrToAllButSome_ShouldChangeOnlyTheSelection()
        {
            var list = new BackupJobDto { Id = "nuit", Schedule = "21:00", Storage = "pbs", Selection = BackupSelection.VmIds, VmIds = [100], KeepDaily = 7 };
            var all = new BackupJobDto { Id = "tout", Selection = BackupSelection.All, Excluded = [101, 102] };

            var toList = BackupCoverageRules.WithGuests(list, [103, 100]);
            var toAll = BackupCoverageRules.WithGuests(all, [101]);

            Assert.Multiple(() =>
            {
                Assert.That(toList.VmIds, Is.EqualTo(new[] { 100, 103 }));
                Assert.That((toList.Schedule, toList.Storage, toList.KeepDaily, toList.Mode), Is.EqualTo(("21:00", "pbs", (int?)7, "")), "mode absent : celui du nœud reste");
                Assert.That(toAll.Excluded, Is.EqualTo(new[] { 102 }));
            });
        }

        void CanRestoreToNew_WhenTheOriginIsOutOfReach_ShouldRefuseEvenWithTheCreation()
        {
            var create = AccessScope.Of([new AccessGrant(Capabilities.VmCreate, ScopeType.Datacenter, "paris", null)], Capabilities.VmCreate);
            var backups = AccessScope.Of([new AccessGrant(Capabilities.VmBackups, ScopeType.Pool, "paris/acme", null)], Capabilities.VmBackups);

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, backups, "paris", Guest(104, "acme"), false), Is.True);
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, backups, "paris", Guest(105, "autre"), false), Is.False, "machine d'un autre pool");
                Assert.That(PbsRestoreRules.CanRestoreToNew(create, backups, "paris", null, false), Is.False, "machine supprimée hors de portée");
                Assert.That(PbsRestoreRules.CanRestoreToNew(AccessScope.Nothing, backups, "paris", Guest(104, "acme"), false), Is.False, "sans la création");
            });
        }

        void Removed_WhenKeepLastThenWeekly_ShouldCountWeeksAlreadyKeptAndNeverRemoveAProtectedOne()
        {
            var monday = new DateTimeOffset(2026, 10, 12, 1, 0, 0, TimeSpan.Zero);
            PbsPruneSnapshot[] group =
            [
                Snap(monday.AddDays(6)), Snap(monday.AddDays(5)), Snap(monday.AddDays(-1)), Snap(monday.AddDays(-2), isProtected: true), Snap(monday.AddDays(-9))
            ];

            var removed = PbsPruneSimulator.Removed(group, Retention(keepLast: 1, keepWeekly: 2), TimeZoneInfo.Utc);

            // keep-last: the 18th; weeks (like PBS, an already kept week does not count): the week of the 11th, then of the 3rd; the protected 10th stays;
            // the 17th, in the already kept week of the 18th, goes.
            Assert.That(removed.Select(s => s.Time), Is.EquivalentTo(new[] { monday.AddDays(5).ToUnixTimeSeconds() }));
        }

        // --- Restore from PBS › Content (no. 32) ---
        void VolId_WhenSnapshotTimeHasAnOffset_ShouldUseUtcWithoutFraction() =>
            Assert.That(PbsRestoreRules.VolId("pbs", "vm", "104", new DateTimeOffset(2026, 10, 17, 22, 0, 5, 300, TimeSpan.FromHours(2))),
                Is.EqualTo("pbs:backup/vm/104/2026-10-17T20:00:05Z"));

        void Preselected_WhenAddingUncoveredVms_ShouldLeaveTestVmsUnchecked(string name, string prefixes, bool expected) =>
            Assert.That(BackupCoverageRules.Preselected(new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 1, Name = name },
                BackupCoverageRules.ParsePrefixes(prefixes)), Is.EqualTo(expected));

        void IsSameMachine_WhenTheNumberIsHeld_ShouldRequireTheSameName(string holder, string backupName, bool expected) =>
            Assert.That(PbsRestoreRules.IsSameMachine(new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", VmId = 104, Name = holder }, backupName),
                Is.EqualTo(expected));

        void GuestTypeOf_WhenBackupType_ShouldGiveTheMachineRestored(string type, GuestType? expected) =>
            Assert.That(PbsRestoreRules.GuestTypeOf(type), Is.EqualTo(expected));

        void Validate_WhenTheRequestIsComplete_ShouldAccept() =>
            Assert.That(PbsRestoreRules.Validate(Request()), Is.Null);

        void Validate_WhenTheBackupIsAHost_ShouldRefuse() =>
            Assert.That(PbsRestoreRules.Validate(Request() with { BackupType = "host" }), Is.EqualTo(Messages.Pbs_Validation_BackupType));

        void Validate_WhenTheNewVmIdIsOutOfRange_ShouldRefuse() =>
            Assert.That(PbsRestoreRules.Validate(Request() with { NewVmId = 12 }), Is.EqualTo(Messages.Clone_VmIdRange));

        void Validate_WhenTheNewNameIsInvalid_ShouldRefuse() =>
            Assert.That(PbsRestoreRules.Validate(Request() with { Name = "nom invalide" }), Is.EqualTo(Messages.Validation_GuestName));

        void BackupName_WhenReadingTheBackupConfig_ShouldGiveTheNameBeforeTheSnapshots(string? config, string expected) =>
            Assert.That(PbsRestoreRules.BackupName(config), Is.EqualTo(expected));

        void IsSameMachine_WhenNoMachineHoldsTheNumber_ShouldRefuse() =>
            Assert.That(PbsRestoreRules.IsSameMachine(null, "compta2"), Is.False);

        // A restored machine takes ITS name, not "restauree".
        void ProposedName_WhenRestoring_ShouldTakeItsOwnNameThenTheKnownOneThenItsNumber() => Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.ProposedName("ifa-openvpn", "autre", "6470302", GuestType.Qemu), Is.EqualTo("ifa-openvpn"));
            Assert.That(PbsRestoreRules.ProposedName("", "ifa-openvpn", "6470302", GuestType.Qemu), Is.EqualTo("ifa-openvpn"), "nom illisible : celui connu");
            Assert.That(PbsRestoreRules.ProposedName(null, "nom invalide !", "104", GuestType.Qemu), Is.EqualTo("vm-104"));
            Assert.That(PbsRestoreRules.ProposedName(" ", null, "105", GuestType.Lxc), Is.EqualTo("ct-105"));
        });

        // Keyed PBS storage, unencrypted backup: "manifest has no signature, but an encryption key is set".
        void KeyRefuses_WhenTheStorageHasAKeyAndTheBackupIsInClear_ShouldRefuseOnlyThatCase() => Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.KeyRefuses("4c:9a:e1:00", null), Is.True);
            Assert.That(PbsRestoreRules.KeyRefuses("1", ""), Is.True);
            Assert.That(PbsRestoreRules.KeyRefuses("4c:9a:e1:00", "4c:9a:e1:00"), Is.False, "sauvegarde chiffrée : comme avant");
            Assert.That(PbsRestoreRules.KeyRefuses(null, null), Is.False, "stockage sans clé : comme avant");
            Assert.That(PbsRestoreRules.KeyRefuses("0", null), Is.False);
        });

        void TempStorageForm_WhenBuilt_ShouldCopyTheServerWithoutTheKeyOnTheNodeOnly()
        {
            var source = new Dictionary<string, string?>
            {
                ["type"] = "pbs", ["server"] = "172.29.0.46", ["datastore"] = "zfs-host3", ["namespace"] = "prod", ["fingerprint"] = "aa:bb", ["port"] = "8007",
                ["username"] = "adminpbs@pbs", ["encryption-key"] = "4c:9a", ["master-pubkey"] = "1", ["prune-backups"] = "keep-all=1", ["nodes"] = "ceph-h1,ceph-h2"
            };
            var form = PbsRestoreRules.TempStorageForm(source, "wilco-tmp-6470302", "ceph-h2", "wilco@pbs!app", "s3cret").ToDictionary(kv => kv.Key, kv => kv.Value);
            Assert.That(form, Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["storage"] = "wilco-tmp-6470302", ["type"] = "pbs", ["server"] = "172.29.0.46", ["port"] = "8007", ["datastore"] = "zfs-host3", ["namespace"] = "prod",
                ["fingerprint"] = "aa:bb", ["username"] = "wilco@pbs!app", ["password"] = "s3cret", ["content"] = "backup", ["nodes"] = "ceph-h2"
            }));
        }

        void TempStorage_WhenNamed_ShouldCarryTheVmNumberAndRewriteTheVolume() => Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.TempStorageId(6470302), Is.EqualTo("wilco-tmp-6470302"));
            Assert.That(PbsRestoreRules.TempStorageVmId("wilco-tmp-6470302"), Is.EqualTo(6470302));
            Assert.That(PbsRestoreRules.TempStorageVmId("wilco-tmp-x"), Is.Null);
            Assert.That(PbsRestoreRules.TempStorageVmId("pbs"), Is.Null);
            Assert.That(PbsRestoreRules.OnStorage("pbs:backup/vm/104/2026-10-02T12:40:13Z", "wilco-tmp-200"), Is.EqualTo("wilco-tmp-200:backup/vm/104/2026-10-02T12:40:13Z"));
        });

        void IsOwnRestore_WhenAnotherTaskTookTheNumber_ShouldNotBeOwn()
        {
            static (string?, string?, string?) Task(string type, int start, string id = "120") => (type, id, Upid(type, start, id));
            static string Upid(string type, int start, string id = "120") => $"UPID:pve1:00000001:00000007:{start:X8}:{type}:{id}:root@pam:";
            var mine = Upid("qmrestore", 1000);
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.IsOwnRestore(mine, [Task("qmrestore", 1000), Task("qmdestroy", 900), Task("qmcreate", 1100, "121"), Task("qmstart", 1100)], 120), Is.True);
                Assert.That(PbsRestoreRules.IsOwnRestore(mine, [Task("qmrestore", 1000), Task("qmcreate", 1100)], 120), Is.False, "numéro repris");
                Assert.That(PbsRestoreRules.IsOwnRestore(null, [], 120), Is.False, "aucune tâche acceptée");
                Assert.That(PbsRestoreRules.IsOwnRestore(mine, null, 120), Is.Null, "tâches illisibles");
            });
        }

        void IsHalfRestored_WhenARestoreFailed_ShouldOnlyTakeItsOwnVmLockedCreate() => Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.IsHalfRestored(wasFree: true, restoreFailed: true, "create"), Is.True);
            Assert.That(PbsRestoreRules.IsHalfRestored(wasFree: false, restoreFailed: true, "create"), Is.False, "VM d'avant : jamais touchée");
            Assert.That(PbsRestoreRules.IsHalfRestored(wasFree: true, restoreFailed: false, "create"), Is.False);
            Assert.That(PbsRestoreRules.IsHalfRestored(wasFree: true, restoreFailed: true, null), Is.False, "Proxmox a nettoyé");
            Assert.That(PbsRestoreRules.IsHalfRestored(wasFree: true, restoreFailed: true, "backup"), Is.False);
        });

        void Removed_WhenTheRetentionKeepsNothing_ShouldRemoveNothing() =>
            Assert.That(PbsPruneSimulator.Removed([Snap(DateTimeOffset.UnixEpoch)], Retention(), TimeZoneInfo.Utc), Is.Empty);

        void Covers_WhenNamespaceAndDepth_ShouldFollowPbs(string jobNs, int? depth, string ns, bool expected) =>
            Assert.That(PbsPruneSimulator.Covers(Retention(keepLast: 1) with { Ns = jobNs, MaxDepth = depth }, ns), Is.EqualTo(expected));
    }

    private static PbsWriterDto Writer(string dc, string name, string storage, string store, string ns) =>
        new() { DatacenterId = dc, DatacenterName = name, Storage = storage, Datastore = store, Namespace = ns };

    private static PbsRestoreRequest Request() => new()
    {
        Storage = "pbs", BackupType = "vm", BackupId = "104", Time = DateTimeOffset.UnixEpoch, Node = "pve1", NewVmId = 118, StartAfter = false
    };

    // ISO week spanning two months: the first job removes the backup of the 31st, the second, run afterwards on what is left, keeps that of the 20th.
    [Test]
    public void Simulate_WhenTwoJobsRunOneAfterTheOther_ShouldApplyTheSecondToWhatTheFirstLeft()
    {
        var sunday = new DateTimeOffset(2026, 2, 1, 2, 0, 0, TimeSpan.Zero);
        PbsPruneSnapshot[] snapshots = [Snap(sunday), Snap(sunday.AddDays(-1)), Snap(sunday.AddDays(-12))];
        PbsRetention[] jobs = [Retention(keepWeekly: 2), new PbsRetention { Store = "backups", KeepMonthly = 2 }];

        var simulation = PbsPruneSimulator.Simulate(snapshots, jobs, "backups", null, TimeZoneInfo.Utc);

        Assert.That(simulation.Groups.Single().Removed, Is.EqualTo(new[] { sunday.AddDays(-1).ToUnixTimeSeconds() }));
    }

    private static PbsPruneSnapshot Snap(DateTimeOffset at, bool isProtected = false, string ns = "", long size = 10) =>
        new(ns, "vm", "104", at.ToUnixTimeSeconds(), size, isProtected);

    private static PbsRetention Retention(int? keepLast = null, int? keepDaily = null, int? keepWeekly = null) =>
        new() { Store = "backups", KeepLast = keepLast, KeepDaily = keepDaily, KeepWeekly = keepWeekly };

    private static GuestSummary Guest(int vmId, string? pool) =>
        new() { DatacenterId = "paris", DatacenterName = "Paris", VmId = vmId, Name = "vm" + vmId, Pool = pool };

    private static GuestSummary Guest(int id, string name, string node, string? pool = null, bool template = false) =>
        new() { DatacenterId = "paris", DatacenterName = "Paris", VmId = id, Name = name, Node = node, Pool = pool, IsTemplate = template, Status = "running" };
}
