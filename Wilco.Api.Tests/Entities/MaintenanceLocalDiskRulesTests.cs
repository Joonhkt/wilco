using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VMs on local disk, maintenance of all nodes: migrate, or leave and stop, without a question (pure core).</summary>
[TestFixture]
public sealed class MaintenanceLocalDiskRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Deserialize_WhenRequestWithoutField_ShouldDefaultToThreshold", Deserialize_WhenRequestWithoutField_ShouldDefaultToThreshold),
            ("KeptRunning_WhenMoveOnly_ShouldKeepTheLeftVmOn", KeptRunning_WhenMoveOnly_ShouldKeepTheLeftVmOn),
            ("ResolveMoves_WhenTwoVmsShareACephWithRoomForOne_ShouldLeaveTheSecond", ResolveMoves_WhenTwoVmsShareACephWithRoomForOne_ShouldLeaveTheSecond),
            ("ResolveMoves_WhenTheChosenStorageNoLongerHasRoom_ShouldSayWhatReplacesIt", ResolveMoves_WhenTheChosenStorageNoLongerHasRoom_ShouldSayWhatReplacesIt),
            ("Choice_WhenVmChosen_ShouldOverrideThreshold", Choice_WhenVmChosen_ShouldOverrideThreshold),
            ("DiskTargets_WhenDisksDoNotFit_ShouldGreyTheStorageWithAReason", DiskTargets_WhenDisksDoNotFit_ShouldGreyTheStorageWithAReason),
            ("Decide_WhenLocked_ShouldAsk", Decide_WhenLocked_ShouldAsk),
            ("IsValid_WhenUnknownValue_ShouldBeFalse", IsValid_WhenUnknownValue_ShouldBeFalse),
            ("DefaultChoice_WhenTotalAboveThreshold_ShouldShutDown", DefaultChoice_WhenTotalAboveThreshold_ShouldShutDown),
            ("Line_WhenBothChoices_ShouldListEachAndIgnored", Line_WhenBothChoices_ShouldListEachAndIgnored),
            ("ResolveMoves_WhenThePersonLeavesTheDisk_ShouldNotCallItReplaced", ResolveMoves_WhenThePersonLeavesTheDisk_ShouldNotCallItReplaced),
            ("Line_WhenAChosenStorageWasReplaced_ShouldSayItInTheJobLine", Line_WhenAChosenStorageWasReplaced_ShouldSayItInTheJobLine),
            ("Ignored_WhenVmUnknownOrWithoutLocalDisk_ShouldListIt", Ignored_WhenVmUnknownOrWithoutLocalDisk_ShouldListIt),
            ("DiskTargets_WhenCephAndNfs_ShouldListCephFirstEvenIfNfsIsFreer", DiskTargets_WhenCephAndNfs_ShouldListCephFirstEvenIfNfsIsFreer),
            ("Decide_WhenLocalDiskShutdownAndServerKeepsUp_ShouldStayRunning", Decide_WhenLocalDiskShutdownAndServerKeepsUp_ShouldStayRunning),
            ("DefaultMoveStorage_WhenCephHasRoom_ShouldPickCeph", DefaultMoveStorage_WhenCephHasRoom_ShouldPickCeph),
            ("DefaultMoveStorage_WhenCephLacksRoom_ShouldLeaveTheVm", DefaultMoveStorage_WhenCephLacksRoom_ShouldLeaveTheVm),
            ("MoveStorage_WhenAnotherSafeStorageChosen_ShouldKeepIt", MoveStorage_WhenAnotherSafeStorageChosen_ShouldKeepIt),
            ("MoveStorage_WhenChosenStorageHasNoSafeRoom_ShouldFallBackToTheDefault", MoveStorage_WhenChosenStorageHasNoSafeRoom_ShouldFallBackToTheDefault),
            ("Decide_WhenLocalDiskAndMigrate_ShouldMigrate", Decide_WhenLocalDiskAndMigrate_ShouldMigrate),
            ("Decide_WhenLocalDiskAndShutdown_ShouldShutDownWithoutQuestion", Decide_WhenLocalDiskAndShutdown_ShouldShutDownWithoutQuestion),
            ("Decide_WhenLocalDiskStoppedAndShutdown_ShouldStay", Decide_WhenLocalDiskStoppedAndShutdown_ShouldStay),
            ("Decide_WhenBlockedOtherwiseAndMigrate_ShouldAsk", Decide_WhenBlockedOtherwiseAndMigrate_ShouldAsk),
            ("DiskTargets_WhenDisksExactlyFit_ShouldBeSafe", DiskTargets_WhenDisksExactlyFit_ShouldBeSafe),
            ("MoveStorage_WhenLeaveChosen_ShouldBeNullEvenIfCephHasRoom", MoveStorage_WhenLeaveChosen_ShouldBeNullEvenIfCephHasRoom),
            ("Line_WhenOnlyMovedDisks_ShouldNameThem", Line_WhenOnlyMovedDisks_ShouldNameThem));

        void Deserialize_WhenRequestWithoutField_ShouldDefaultToThreshold()
        {
            var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var cluster = JsonSerializer.Deserialize<ClusterUpdateRequest>("""{"deleteSnapshots":true}""", web)!;
            var node = JsonSerializer.Deserialize<MaintenanceRequest>("{}", web)!;
            var chosen = JsonSerializer.Deserialize<ClusterUpdateRequest>("""{"localDisks":{"101":1}}""", web)!;

            Assert.Multiple(() =>
            {
                Assert.That(cluster.LocalDisks, Is.Empty);
                Assert.That(node.LocalDiskShutdownVmIds, Is.Empty);
                Assert.That(chosen.LocalDisks[101], Is.EqualTo(MaintenanceLocalDisks.Shutdown));
            });
        }

        void KeptRunning_WhenMoveOnly_ShouldKeepTheLeftVmOn()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(true, true, MaintenancePlanner.MoveOnly), Is.True, "Déplacer seulement : la VM reste allumée");
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(true, true, MaintenancePlanner.MoveOnly & ~MaintenanceOperations.Return), Is.True, "même sans retour des VM");
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(true, true, MaintenancePlanner.RebootOnly), Is.False, "Redémarrer : le serveur s'arrête, la VM est éteinte");
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(true, true, MaintenanceOperations.All), Is.False, "Mettre à jour : idem");
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(false, true, MaintenancePlanner.MoveOnly), Is.False, "une VM qui part n'est pas concernée");
                Assert.That(MaintenanceLocalDiskRules.KeptRunning(true, false, MaintenancePlanner.MoveOnly), Is.False, "une VM arrêtée n'a rien à garder allumé");
            });
        }

        void ResolveMoves_WhenTwoVmsShareACephWithRoomForOne_ShouldLeaveTheSecond()
        {
            StorageSummary[] shared = [Shared("ceph", "rbd", 80)];

            var plans = MaintenanceLocalDiskRules.ResolveMoves(
                [new MaintenanceLocalDiskRules.MoveCase(1, 50 * Gib, shared), new MaintenanceLocalDiskRules.MoveCase(2, 40 * Gib, shared)], null, null);

            Assert.Multiple(() =>
            {
                Assert.That(plans[1].Storage, Is.EqualTo("ceph"));
                Assert.That(plans[2].Storage, Is.Null, "la place de la première est déjà prise");
                Assert.That(plans[2].Targets.Single().Safe, Is.False);
            });
        }

        void ResolveMoves_WhenTheChosenStorageNoLongerHasRoom_ShouldSayWhatReplacesIt()
        {
            StorageSummary[] shared = [Shared("ceph", "rbd", 200), Shared("nas", "nfs", 60)];

            var plans = MaintenanceLocalDiskRules.ResolveMoves(
                [new MaintenanceLocalDiskRules.MoveCase(1, 50 * Gib, shared), new MaintenanceLocalDiskRules.MoveCase(2, 40 * Gib, shared)], null,
                new Dictionary<int, string> { [1] = "nas", [2] = "nas" });

            Assert.Multiple(() =>
            {
                Assert.That((plans[1].Storage, plans[1].Replaced), Is.EqualTo(("nas", (string?)null)));
                Assert.That((plans[2].Storage, plans[2].Replaced), Is.EqualTo(("ceph", "nas")), "la place de nas est prise par la première");
            });
        }

        void Choice_WhenVmChosen_ShouldOverrideThreshold()
        {
            var chosen = new Dictionary<int, MaintenanceLocalDisks> { [1] = MaintenanceLocalDisks.Migrate, [2] = (MaintenanceLocalDisks)9 };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.Choice(1, 500, chosen, 100), Is.EqualTo(MaintenanceLocalDisks.Migrate));
                Assert.That(MaintenanceLocalDiskRules.Choice(2, 500, chosen, 100), Is.EqualTo(MaintenanceLocalDisks.Shutdown));
                Assert.That(MaintenanceLocalDiskRules.Choice(3, 50, chosen, 100), Is.EqualTo(MaintenanceLocalDisks.Migrate));
            });
        }

        void DiskTargets_WhenDisksDoNotFit_ShouldGreyTheStorageWithAReason()
        {
            var targets = MaintenanceLocalDiskRules.DiskTargets([Shared("ceph", "rbd", 40)], 50 * Gib);

            Assert.Multiple(() =>
            {
                Assert.That(targets.Single().Safe, Is.False);
                Assert.That(targets.Single().Reason, Is.Not.Null.And.Not.Empty);
                Assert.That(targets.Single().Free, Is.EqualTo(40 * Gib));
            });
        }

        void Decide_WhenLocked_ShouldAsk()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.Decide(true, true, true, false, MaintenanceLocalDisks.Shutdown), Is.EqualTo(MaintenanceLocalDiskOutcome.Ask));
                Assert.That(MaintenanceLocalDiskRules.Decide(false, true, true, false, MaintenanceLocalDisks.Migrate), Is.EqualTo(MaintenanceLocalDiskOutcome.Ask));
            });
        }

        void IsValid_WhenUnknownValue_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.IsValid(MaintenanceLocalDisks.Shutdown), Is.True);
                Assert.That(MaintenanceLocalDiskRules.IsValid((MaintenanceLocalDisks)7), Is.False);
            });
        }

        void DefaultChoice_WhenTotalAboveThreshold_ShouldShutDown()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.DefaultChoice(100, 100), Is.EqualTo(MaintenanceLocalDisks.Migrate));
                Assert.That(MaintenanceLocalDiskRules.DefaultChoice(101, 100), Is.EqualTo(MaintenanceLocalDisks.Shutdown));
            });
        }

        void Line_WhenBothChoices_ShouldListEachAndIgnored()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceLocalDiskRules.Line(["a (1)"], [], []), Is.Not.Empty);
                Assert.That(MaintenanceLocalDiskRules.Line(["a (1)"], ["b (2)"], [7]), Does.Contain("a (1)").And.Contain("b (2)").And.Contain("7"));
            });
        }

        void ResolveMoves_WhenThePersonLeavesTheDisk_ShouldNotCallItReplaced()
        {
            var plans = MaintenanceLocalDiskRules.ResolveMoves([new MaintenanceLocalDiskRules.MoveCase(1, 50 * Gib, [Shared("nas", "nfs", 10)])],
                new Dictionary<int, MaintenanceLocalDisks> { [1] = MaintenanceLocalDisks.Shutdown }, new Dictionary<int, string> { [1] = "nas" });

            Assert.That(plans[1].Replaced, Is.Null);
        }

        void Line_WhenAChosenStorageWasReplaced_ShouldSayItInTheJobLine()
        {
            var line = MaintenanceLocalDiskRules.Line([], [], [], ["a (1) → ceph"],
                [MaintenanceLocalDiskRules.Replaced("a (1)", "nas", "ceph"), MaintenanceLocalDiskRules.Replaced("b (2)", "nas", null)]);

            Assert.That(line, Does.Contain("a (1) : nas → ceph").And.Contain("b (2) : nas → laissée sur son nœud"));
        }

        void Ignored_WhenVmUnknownOrWithoutLocalDisk_ShouldListIt()
        {
            var chosen = new Dictionary<int, MaintenanceLocalDisks> { [7] = MaintenanceLocalDisks.Shutdown, [1] = MaintenanceLocalDisks.Migrate };

            Assert.That(MaintenanceLocalDiskRules.Ignored(chosen, [1, 2]), Is.EqualTo(new[] { 7 }));
        }

        void DiskTargets_WhenCephAndNfs_ShouldListCephFirstEvenIfNfsIsFreer()
        {
            var targets = MaintenanceLocalDiskRules.DiskTargets([Shared("nas", "nfs", 900), Shared("ceph", "rbd", 100)], 50 * Gib);

            Assert.That(targets.Select(t => t.Storage), Is.EqualTo(new[] { "ceph", "nas" }));
        }

        void Decide_WhenLocalDiskShutdownAndServerKeepsUp_ShouldStayRunning() =>
            Assert.That(MaintenanceLocalDiskRules.Decide(true, true, false, false, MaintenanceLocalDisks.Shutdown, serverKeepsUp: true),
                Is.EqualTo(MaintenanceLocalDiskOutcome.StayRunning));

        void DefaultMoveStorage_WhenCephHasRoom_ShouldPickCeph() =>
            Assert.That(MaintenanceLocalDiskRules.DefaultMoveStorage(MaintenanceLocalDiskRules.DiskTargets([Shared("nas", "nfs", 900), Shared("ceph", "rbd", 100)], 50 * Gib)),
                Is.EqualTo("ceph"));

        void DefaultMoveStorage_WhenCephLacksRoom_ShouldLeaveTheVm() =>
            Assert.That(MaintenanceLocalDiskRules.DefaultMoveStorage(MaintenanceLocalDiskRules.DiskTargets([Shared("nas", "nfs", 900), Shared("ceph", "rbd", 10)], 50 * Gib)),
                Is.Null);

        void MoveStorage_WhenAnotherSafeStorageChosen_ShouldKeepIt() =>
            Assert.That(MaintenanceLocalDiskRules.MoveStorage(MaintenanceLocalDiskRules.DiskTargets([Shared("ceph", "rbd", 100), Shared("nas", "nfs", 900)], 50 * Gib),
                MaintenanceLocalDisks.MoveDisk, "nas"), Is.EqualTo("nas"));

        void MoveStorage_WhenChosenStorageHasNoSafeRoom_ShouldFallBackToTheDefault() =>
            Assert.That(MaintenanceLocalDiskRules.MoveStorage(MaintenanceLocalDiskRules.DiskTargets([Shared("ceph", "rbd", 100), Shared("nas", "nfs", 10)], 50 * Gib),
                MaintenanceLocalDisks.MoveDisk, "nas"), Is.EqualTo("ceph"));

        void Decide_WhenLocalDiskAndMigrate_ShouldMigrate() =>
            Assert.That(MaintenanceLocalDiskRules.Decide(true, true, false, false, MaintenanceLocalDisks.Migrate), Is.EqualTo(MaintenanceLocalDiskOutcome.Migrate));

        void Decide_WhenLocalDiskAndShutdown_ShouldShutDownWithoutQuestion() =>
            Assert.That(MaintenanceLocalDiskRules.Decide(true, true, false, false, MaintenanceLocalDisks.Shutdown), Is.EqualTo(MaintenanceLocalDiskOutcome.ShutDown));

        void Decide_WhenLocalDiskStoppedAndShutdown_ShouldStay() =>
            Assert.That(MaintenanceLocalDiskRules.Decide(true, false, false, false, MaintenanceLocalDisks.Shutdown), Is.EqualTo(MaintenanceLocalDiskOutcome.Stay));

        void Decide_WhenBlockedOtherwiseAndMigrate_ShouldAsk() =>
            Assert.That(MaintenanceLocalDiskRules.Decide(true, true, false, true, MaintenanceLocalDisks.Migrate), Is.EqualTo(MaintenanceLocalDiskOutcome.Ask));

        void DiskTargets_WhenDisksExactlyFit_ShouldBeSafe() =>
            Assert.That(MaintenanceLocalDiskRules.DiskTargets([Shared("ceph", "rbd", 50)], 50 * Gib).Single().Safe, Is.True);

        void MoveStorage_WhenLeaveChosen_ShouldBeNullEvenIfCephHasRoom() =>
            Assert.That(MaintenanceLocalDiskRules.MoveStorage(MaintenanceLocalDiskRules.DiskTargets([Shared("ceph", "rbd", 100)], 50 * Gib), MaintenanceLocalDisks.Shutdown, null), Is.Null);

        void Line_WhenOnlyMovedDisks_ShouldNameThem() =>
            Assert.That(MaintenanceLocalDiskRules.Line([], [], [], ["a (1) → ceph"]), Does.Contain("a (1) → ceph"));
    }

    private const long Gib = 1L << 30;

    private static StorageSummary Shared(string id, string type, long freeGib, long totalGib = 1000) => new()
    {
        DatacenterId = "dc", Storage = id, Node = "n1", Type = type, Shared = true, Active = true, Content = "images", Total = totalGib * Gib, Used = (totalGib - freeGib) * Gib
    };

    [Test]
    public void Unseen_WhenAVmWouldStopOrMoveItsDiskWithoutHavingBeenShown_ShouldNameIt()
    {
        static ClusterLocalDiskGuestDto Vm(string name, MaintenanceLocalDisks choice, string? storage = null) =>
            new() { VmId = 101, Name = name, Choice = choice, MoveStorage = storage };
        var shutDown = Vm("web", MaintenanceLocalDisks.Shutdown);

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceLocalDiskRules.Unseen([shutDown], [shutDown]), Is.Empty);
            Assert.That(MaintenanceLocalDiskRules.Unseen([], [shutDown]), Is.EqualTo(new[] { "web (101)" }), "apparue depuis");
            Assert.That(MaintenanceLocalDiskRules.Unseen([Vm("web", MaintenanceLocalDisks.Migrate)], [shutDown]), Is.EqualTo(new[] { "web (101)" }), "montrée migrée");
            Assert.That(MaintenanceLocalDiskRules.Unseen([Vm("ancienne", MaintenanceLocalDisks.Shutdown)], [shutDown]), Is.EqualTo(new[] { "web (101)" }), "numéro repris");
            Assert.That(MaintenanceLocalDiskRules.Unseen([Vm("web", MaintenanceLocalDisks.MoveDisk, "ceph")], [Vm("web", MaintenanceLocalDisks.MoveDisk, "nfs")]),
                Is.EqualTo(new[] { "web (101)" }), "autre stockage");
            Assert.That(MaintenanceLocalDiskRules.Unseen([], [Vm("web", MaintenanceLocalDisks.Migrate)]), Is.Empty, "elle part sans s'arrêter");
            Assert.That(MaintenanceLocalDiskRules.Unseen(null, [shutDown]), Is.Empty, "rien à comparer");
        });
    }
}
