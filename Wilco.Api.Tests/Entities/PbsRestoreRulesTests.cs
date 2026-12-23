using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PbsRestoreRulesTests
{
    [Test]
    public void Matches_WhenTheOptionsAreOfThePreviousSnapshot_ShouldRefuse()
    {
        var at = new DateTimeOffset(2026, 11, 12, 20, 0, 0, TimeSpan.Zero);
        var shown = new PbsSnapshotDto { BackupType = "vm", BackupId = "104", Time = at };
        var previous = new PbsRestoreOptionsDto { DatacenterId = "dc", DatacenterName = "Labo", Storage = "pbs1", VolId = PbsRestoreRules.VolId("pbs1", "vm", "104", at.AddDays(-1)) };
        var current = previous with { VolId = PbsRestoreRules.VolId("pbs1", "vm", "104", at) };

        Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.Matches(previous, shown, ""), Is.False, "volume de la sauvegarde d'avant");
            Assert.That(PbsRestoreRules.Matches(current, shown, ""), Is.True);
        });
    }

    [Test]
    public void Matches_WhenAFileArchiveIsShown_ShouldCompareItsVolume()
    {
        var shown = new PbsSnapshotDto { BackupType = "vm", BackupId = "104", Time = DateTimeOffset.UnixEpoch };
        var options = new PbsRestoreOptionsDto { DatacenterId = "dc", DatacenterName = "Labo", Storage = "nas", VolId = "nas:backup/vzdump-qemu-104-2026_11_12-02_00_00.vma.zst" };

        Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.Matches(options, shown, "nas:backup/vzdump-qemu-104-2026_11_12-02_00_00.vma.zst"), Is.True);
            Assert.That(PbsRestoreRules.Matches(options, shown, "nas:backup/vzdump-qemu-104-2026_11_11-02_00_00.vma.zst"), Is.False);
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsVmIdTaken_WhenAConflictNamesTheNumber_ShouldOfferAnotherOne", IsVmIdTaken_WhenAConflictNamesTheNumber_ShouldOfferAnotherOne),
            ("FromVmBackup_WhenTheBackupIsOnADeclaredPbs_ShouldGiveItsGroupAndSnapshot", FromVmBackup_WhenTheBackupIsOnADeclaredPbs_ShouldGiveItsGroupAndSnapshot),
            ("FromFileBackup_WhenTheBackupIsANasArchive_ShouldDescribeTheMachine", FromFileBackup_WhenTheBackupIsANasArchive_ShouldDescribeTheMachine),
            ("FromFileBackup_WhenTheBackupIsOnAPbs_ShouldGiveNothing", FromFileBackup_WhenTheBackupIsOnAPbs_ShouldGiveNothing),
            ("OrderNodes_WhenTheOriginIsAmongThem_ShouldPutItFirstThenTheFreestRam", OrderNodes_WhenTheOriginIsAmongThem_ShouldPutItFirstThenTheFreestRam),
            ("CopyOverrides_WhenRestoringToANewVm_ShouldDropAutostartAndClientTagsAndMarkTheCopy", CopyOverrides_WhenRestoringToANewVm_ShouldDropAutostartAndClientTagsAndMarkTheCopy),
            ("BackupSize_WhenTheConfigGivesCoresSocketsAndMemory_ShouldMultiplyAndStopAtTheFirstSnapshot", BackupSize_WhenTheConfigGivesCoresSocketsAndMemory_ShouldMultiplyAndStopAtTheFirstSnapshot),
            ("MissingOrigins_WhenAnOriginStorageIsLocalToAnotherNode_ShouldNameIt", MissingOrigins_WhenAnOriginStorageIsLocalToAnotherNode_ShouldNameIt),
            ("LinkDownNets_WhenTheMacIsKept_ShouldKeepTheOriginalAddresses", LinkDownNets_WhenTheMacIsKept_ShouldKeepTheOriginalAddresses),
            ("LocationNeedsAttention_WhenNoNodeOrTheOriginsAreMissing_ShouldOpenTheSection", LocationNeedsAttention_WhenNoNodeOrTheOriginsAreMissing_ShouldOpenTheSection),
            ("LinkDownNets_WhenTheBackupHasCards_ShouldUnplugThemWithoutTheirMac", LinkDownNets_WhenTheBackupHasCards_ShouldUnplugThemWithoutTheirMac),
            ("TestLine_WhenNoMessage_ShouldNotEndWithColon", TestLine_WhenNoMessage_ShouldNotEndWithColon),
            ("StartAfterRefusal_WhenTheOriginalStillExists_ShouldRefuseAndNameIt", StartAfterRefusal_WhenTheOriginalStillExists_ShouldRefuseAndNameIt),
            ("LocationSummary_WhenTheStorageIsEmpty_ShouldSayTheOriginalOnes", LocationSummary_WhenTheStorageIsEmpty_ShouldSayTheOriginalOnes),
            ("LinkDownNets_WhenAContainer_ShouldDropTheHardwareAddress", LinkDownNets_WhenAContainer_ShouldDropTheHardwareAddress),
            ("StartAfterRefusal_WhenTheCardsAreUnplugged_ShouldAllowTheStart", StartAfterRefusal_WhenTheCardsAreUnplugged_ShouldAllowTheStart),
            ("""SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne ("102071", new[] { 100, 100000 }, 100001)""", () => Assert.That(SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne("102071", new[] { 100, 100000 }, 100001), Is.EqualTo(102071))),
            ("""SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne ("102071", new[] { 102071 }, 100001)""", () => Assert.That(SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne("102071", new[] { 102071 }, 100001), Is.EqualTo(100001))),
            ("""SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne ("ct-abc", new int[0], 100001)""", () => Assert.That(SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne("ct-abc", Array.Empty<int>(), 100001), Is.EqualTo(100001))),
            ("""SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne ("50", new int[0], 100001)""", () => Assert.That(SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne("50", Array.Empty<int>(), 100001), Is.EqualTo(100001))),
            ("""Source_WhenTheBackupNameIsKnownOrNot_ShouldNameTheSourceAndItsDate ("compta", "VM 104")""", () => Assert.That(Source_WhenTheBackupNameIsKnownOrNot_ShouldNameTheSourceAndItsDate("compta", "VM 104"), Is.EqualTo("compta (21/10 02:55)"))),
            ("""Source_WhenTheBackupNameIsKnownOrNot_ShouldNameTheSourceAndItsDate ("", "VM 104")""", () => Assert.That(Source_WhenTheBackupNameIsKnownOrNot_ShouldNameTheSourceAndItsDate("", "VM 104"), Is.EqualTo("VM 104 (21/10 02:55)"))));

        void FromFileBackup_WhenTheBackupIsANasArchive_ShouldDescribeTheMachine()
        {
            var created = new DateTimeOffset(2026, 11, 8, 1, 0, 1, TimeSpan.Zero);
            var backup = new BackupDto
            {
                VolId = "nas-sauv:backup/vzdump-lxc-205-2026_11_08-02_00_01.tar.zst", Storage = "nas-sauv", Size = 42, Created = created, Notes = "nuit",
                Protected = true
            };
            var snapshot = PbsRestoreRules.FromFileBackup(backup);
            Assert.That(snapshot, Is.Not.Null);
            Assert.That((snapshot!.BackupType, snapshot.BackupId, snapshot.Time, snapshot.Size, snapshot.Namespace, snapshot.Comment, snapshot.Protected),
                Is.EqualTo(("ct", "205", created, 42L, "", "nuit", true)));
        }

        void FromFileBackup_WhenTheBackupIsOnAPbs_ShouldGiveNothing()
        {
            var backup = new BackupDto { VolId = "pbs:backup/vm/101/2026-11-08T01:00:01Z", Storage = "pbs", Format = "pbs-vm" };
            Assert.That(PbsRestoreRules.FromFileBackup(backup), Is.Null);
        }

        void FromVmBackup_WhenTheBackupIsOnADeclaredPbs_ShouldGiveItsGroupAndSnapshot()
        {
            var backup = new BackupDto { VolId = "pbs:backup/vm/5000/2026-10-22T00:55:00Z", Storage = "pbs", Size = 42, Format = "pbs-vm" };
            GuestPbsGroupDto[] groups =
            [
                new() { Storage = "pbs", ServerId = null, Datastore = "backups", Group = "vm/5000" },
                new() { Storage = "pbs", ServerId = "pbs-paris", Datastore = "backups", Namespace = "pve-paris", Group = "vm/5000" }
            ];

            var found = PbsRestoreRules.FromVmBackup(backup, groups);
            var vzdump = PbsRestoreRules.FromVmBackup(backup with { VolId = "local:backup/vzdump-qemu-5000-2026_10_22-00_55_00.vma.zst" }, groups);

            Assert.Multiple(() =>
            {
                Assert.That(found?.Group.ServerId, Is.EqualTo("pbs-paris"), "PBS déclaré seulement");
                Assert.That(found?.Snapshot.Time, Is.EqualTo(new DateTimeOffset(2026, 10, 22, 0, 55, 0, TimeSpan.Zero)));
                Assert.That(found?.Snapshot.Namespace, Is.EqualTo("pve-paris"));
                Assert.That(vzdump, Is.Null, "fichier vzdump : pas de nouvelle VM d'ici");
            });
        }

        // <summary>The target node first offers the original host, then the most free RAM; the recommended one is the freest.</summary>
        void OrderNodes_WhenTheOriginIsAmongThem_ShouldPutItFirstThenTheFreestRam()
        {
            const long gib = 1L << 30;
            PbsRestoreNodeDto[] nodes = [new("pve-01", 64 * gib, 60 * gib), new("pve-02", 64 * gib, 10 * gib), new("pve-03", 64 * gib, 30 * gib)];

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.OrderNodes(nodes, "pve-01").Select(n => n.Name), Is.EqualTo(new[] { "pve-01", "pve-02", "pve-03" }), "origine la plus pleine, quand même en tête");
                Assert.That(PbsRestoreRules.OrderNodes(nodes, "pve-03").Select(n => n.Name), Is.EqualTo(new[] { "pve-03", "pve-02", "pve-01" }));
                Assert.That(PbsRestoreRules.OrderNodes(nodes, null).Select(n => n.Name), Is.EqualTo(new[] { "pve-02", "pve-03", "pve-01" }), "origine inconnue : le plus libre d'abord");
                Assert.That(PbsRestoreRules.OrderNodes(nodes, "pve-99").Select(n => n.Name), Is.EqualTo(new[] { "pve-02", "pve-03", "pve-01" }), "origine hors choix (maintenance)");
                Assert.That(PbsRestoreRules.RecommendedNode(nodes), Is.EqualTo("pve-02"));
                Assert.That(PbsRestoreRules.RecommendedNode([]), Is.Null);
            });
        }

        void CopyOverrides_WhenRestoringToANewVm_ShouldDropAutostartAndClientTagsAndMarkTheCopy()
        {
            var overrides = PbsRestoreRules.CopyOverrides("Copie de restauration de compta");

            Assert.Multiple(() =>
            {
                Assert.That(overrides["onboot"], Is.EqualTo("0"));
                Assert.That(overrides["tags"], Is.EqualTo(PbsRestoreRules.CopyTag), "tags du client remplacés");
                Assert.That(overrides["description"], Is.EqualTo("Copie de restauration de compta"));
                Assert.That(overrides.ContainsKey("pool"), Is.False, "aucun pool : la copie n'entre dans aucun client");
            });
        }

        void BackupSize_WhenTheConfigGivesCoresSocketsAndMemory_ShouldMultiplyAndStopAtTheFirstSnapshot()
        {
            const string config = "cores: 2\nsockets: 2\nmemory: 4096\nname: compta\n[snap1]\ncores: 16\nmemory: 1\n";

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.BackupSize(config), Is.EqualTo(((int?)4, (long?)4096)));
                Assert.That(PbsRestoreRules.BackupSize("memory: 512"), Is.EqualTo(((int?)null, (long?)512)));
                Assert.That(PbsRestoreRules.BackupSize("cores: abc"), Is.EqualTo(((int?)null, (long?)null)));
                Assert.That(PbsRestoreRules.BackupSize(null), Is.EqualTo(((int?)null, (long?)null)));
            });
        }

        void MissingOrigins_WhenAnOriginStorageIsLocalToAnotherNode_ShouldNameIt()
        {
            StorageSummary On(string storage, string node) => new() { DatacenterId = "dc", Storage = storage, Node = node };
            var storages = new[] { On("zfs-fast", "pve-01"), On("ceph-vm", "pve-01"), On("ceph-vm", "pve-02") };

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.MissingOrigins(["zfs-fast", "ceph-vm"], storages, "pve-02"), Is.EqualTo(new[] { "zfs-fast" }));
                Assert.That(PbsRestoreRules.MissingOrigins(["zfs-fast", "ceph-vm"], storages, "pve-01"), Is.Empty);
                Assert.That(PbsRestoreRules.MissingOrigins([], storages, "pve-02"), Is.Empty, "configuration illisible : rien à dire");
            });
        }

        void LinkDownNets_WhenTheMacIsKept_ShouldKeepTheOriginalAddresses()
        {
            // With "Regenerate MAC addresses" unchecked, the copy still got a new MAC (card rewritten without MAC).
            const string config = "net0: virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1\n";

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.LinkDownNets(config, qemu: true, keepMac: true)["net0"], Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=1"));
                Assert.That(PbsRestoreRules.LinkDownNets("net0: name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01", qemu: false, keepMac: true)["net0"],
                    Is.EqualTo("name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,link_down=1"));
            });
        }

        void LocationNeedsAttention_WhenNoNodeOrTheOriginsAreMissing_ShouldOpenTheSection()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.LocationNeedsAttention(2, "", 0), Is.False, "tout va bien : replié");
                Assert.That(PbsRestoreRules.LocationNeedsAttention(0, "", 0), Is.True, "aucun nœud");
                Assert.That(PbsRestoreRules.LocationNeedsAttention(2, "", 1), Is.True, "origine absente du nœud");
                Assert.That(PbsRestoreRules.LocationNeedsAttention(2, "local-lvm", 1), Is.False, "un stockage est choisi");
            });
        }

        void LinkDownNets_WhenTheBackupHasCards_ShouldUnplugThemWithoutTheirMac()
        {
            const string config = "name: compta\nnet0: virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1\nnet1: e1000=BC:24:11:00:00:02,bridge=vnet1,link_down=0\n"
                                  + "[snap1]\nnet2: virtio=BC:24:11:00:00:03,bridge=vmbr0\n";

            var nets = PbsRestoreRules.LinkDownNets(config, qemu: true);

            Assert.That(nets, Is.EqualTo(new Dictionary<string, string>
            {
                ["net0"] = "virtio,bridge=vmbr0,firewall=1,link_down=1", ["net1"] = "e1000,bridge=vnet1,link_down=1"
            }));
        }

        void TestLine_WhenNoMessage_ShouldNotEndWithColon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.TestLine("01/11 14:05", ""), Is.EqualTo("01/11 14:05"));
                Assert.That(PbsRestoreRules.TestLine("01/11 14:05", null), Is.EqualTo("01/11 14:05"));
                Assert.That(PbsRestoreRules.TestLine("01/11 14:05", "Agent muet"), Is.EqualTo("01/11 14:05 : Agent muet"));
            });
        }

        // <summary>A copy started next to the original took back its static IP (net0 of an LXC, ipconfig0): two machines, one address.</summary>
        void StartAfterRefusal_WhenTheOriginalStillExists_ShouldRefuseAndNameIt()
        {
            var original = new GuestSummary { DatacenterId = "dc", DatacenterName = "dc", VmId = 120077, Name = "t7-alpine", Type = GuestType.Lxc };

            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.StartAfterRefusal(original), Does.Contain("t7-alpine"));
                Assert.That(PbsRestoreRules.StartAfterRefusal(null), Is.Null, "machine supprimée : la copie reprend sa place, elle peut démarrer");
            });
        }

        void IsVmIdTaken_WhenAConflictNamesTheNumber_ShouldOfferAnotherOne() =>
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.IsVmIdTaken(new ErrorDetail { Code = ApiErrorCodes.Conflict, Message = "N° 104 déjà pris" }, 104), Is.True);
                Assert.That(PbsRestoreRules.IsVmIdTaken(new ErrorDetail { Code = ApiErrorCodes.Conflict, Message = "N° 1045 déjà pris" }, 104), Is.False);
                Assert.That(PbsRestoreRules.IsVmIdTaken(new ErrorDetail { Code = ApiErrorCodes.ValidationError, Message = "N° 104 déjà pris" }, 104), Is.False);
                Assert.That(PbsRestoreRules.IsVmIdTaken(null, 104), Is.False);
            });

        void LocationSummary_WhenTheStorageIsEmpty_ShouldSayTheOriginalOnes()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PbsRestoreRules.LocationSummary("pve1", "", "stockages d'origine"), Is.EqualTo("pve1 · stockages d'origine"));
                Assert.That(PbsRestoreRules.LocationSummary("pve2", "local-lvm", "x"), Is.EqualTo("pve2 · local-lvm"));
            });
        }

        void LinkDownNets_WhenAContainer_ShouldDropTheHardwareAddress() =>
            Assert.That(PbsRestoreRules.LinkDownNets("net0: name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:01,ip=10.0.0.5/24", qemu: false)["net0"],
                Is.EqualTo("name=eth0,bridge=vmbr0,ip=10.0.0.5/24,link_down=1"));

        void StartAfterRefusal_WhenTheCardsAreUnplugged_ShouldAllowTheStart() =>
            Assert.That(PbsRestoreRules.StartAfterRefusal(new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", Name = "compta" }, linkDown: true), Is.Null);

        int SuggestedVmId_WhenTheDeletedVmNumberIsFreeOrNot_ShouldReuseItOrTakeTheNextOne(string backupId, int[] taken, int next) =>
            PbsRestoreRules.SuggestedVmId(backupId, taken, next);

        string Source_WhenTheBackupNameIsKnownOrNot_ShouldNameTheSourceAndItsDate(string name, string label) =>
            PbsRestoreRules.Source(name, label, new DateTimeOffset(2026, 10, 21, 2, 55, 0, TimeSpan.FromHours(2)));
    }
}
