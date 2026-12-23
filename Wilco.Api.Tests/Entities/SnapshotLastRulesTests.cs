using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Roll back to the last snapshot", "… and delete it", "Delete the last snapshot": the choice of the targeted snapshot (pure core).</summary>
[TestFixture]
public sealed class SnapshotLastRulesTests
{
    private static readonly DateTimeOffset _Noon = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_ShouldListTheLatestOfEachVmAndSetAsideTheOnesWithoutSnapshotAndTemplates", Plan_ShouldListTheLatestOfEachVmAndSetAsideTheOnesWithoutSnapshotAndTemplates),
            ("OnZfs_WhenADiskIsOnAZfsPool_ShouldBeTrue", OnZfs_WhenADiskIsOnAZfsPool_ShouldBeTrue),
            ("Last_ShouldPreferTheMarkedOneThenTheMostRecent", Last_ShouldPreferTheMarkedOneThenTheMostRecent),
            ("Confirmed_ShouldAskTheVmNameForOneAndASentenceForSeveral", Confirmed_ShouldAskTheVmNameForOneAndASentenceForSeveral),
            ("Rule_ShouldNameTheMarkedSnapshotThenTheMostRecent", () => Assert.That(SnapshotLastRules.Rule, Does.Contain("vous êtes ici").And.Contain("plus récent"))),
            ("Header_ShouldNameTheLatestWithItsDateAndTime", Header_ShouldNameTheLatestWithItsDateAndTime),
            ("Unavailable_ShouldGiveTheReasonWhenThereIsNoSnapshotOrNoReadYet", Unavailable_ShouldGiveTheReasonWhenThereIsNoSnapshotOrNoReadYet),
            ("Action_ShouldSayWhetherItRollsBackAndDeletes (SnapshotLastAction.Rollback, true, false)", () => Action_ShouldSayWhetherItRollsBackAndDeletes(SnapshotLastAction.Rollback, true, false)),
            ("Action_ShouldSayWhetherItRollsBackAndDeletes (SnapshotLastAction.RollbackDelete, true, true)", () => Action_ShouldSayWhetherItRollsBackAndDeletes(SnapshotLastAction.RollbackDelete, true, true)),
            ("Action_ShouldSayWhetherItRollsBackAndDeletes (SnapshotLastAction.Delete, false, true)", () => Action_ShouldSayWhetherItRollsBackAndDeletes(SnapshotLastAction.Delete, false, true)),
            ("LatestName_WhenCurrentHasAParent_ShouldTakeThatParentEvenIfAnotherIsMoreRecentlyDated", LatestName_WhenCurrentHasAParent_ShouldTakeThatParentEvenIfAnotherIsMoreRecentlyDated),
            ("BeforeRollbackName_WhenTakenInTheSameMinute_ShouldAddASuffix", BeforeRollbackName_WhenTakenInTheSameMinute_ShouldAddASuffix),
            ("BeforeRollbackName_WhenFree_ShouldUseDayMonthAndTime", BeforeRollbackName_WhenFree_ShouldUseDayMonthAndTime),
            ("LatestName_WhenCurrentIsMissing_ShouldTakeTheMostRecentlyDated", LatestName_WhenCurrentIsMissing_ShouldTakeTheMostRecentlyDated),
            ("LatestName_WhenCurrentPointsToAnUnknownParent_ShouldFallBackToTheMostRecentlyDated", LatestName_WhenCurrentPointsToAnUnknownParent_ShouldFallBackToTheMostRecentlyDated),
            ("LatestName_WhenThereIsNoSnapshot_ShouldBeNull", LatestName_WhenThereIsNoSnapshot_ShouldBeNull),
            ("SameAsSeen_WhenTheLatestChangedSinceTheWindow_ShouldBeFalse", SameAsSeen_WhenTheLatestChangedSinceTheWindow_ShouldBeFalse));

        void Plan_ShouldListTheLatestOfEachVmAndSetAsideTheOnesWithoutSnapshotAndTemplates()
        {
            var snapshots = new[] { new SnapshotDto { Name = "a", Created = _Noon }, new SnapshotDto { Name = "b", Created = _Noon.AddHours(1), Latest = true, IncludesRam = true } };
            SnapshotLastRules.Input[] guests =
            [
                new("dc", 103, "web", true, false, snapshots), new("dc", 101, "vide", false, false, []), new("dc", 105, "modele", false, true, snapshots)
            ];

            var rollback = SnapshotLastRules.Plan(guests, SnapshotLastAction.Rollback);
            var delete = SnapshotLastRules.Plan(guests, SnapshotLastAction.Delete);

            Assert.Multiple(() =>
            {
                Assert.That(rollback.Items.Select(i => (i.VmId, i.Snapshot, i.IncludesRam, i.Running)), Is.EqualTo(new[] { (103, "b", true, true) }));
                Assert.That(rollback.Skipped.Select(s => (s.VmId, s.Reason)),
                    Is.EqualTo(new[] { (101, Messages.Snapshot_Last_None), (105, Messages.Snapshot_Last_Template) }), "sans snapshot, et un modèle n'y revient pas");
                Assert.That(delete.Items.Select(i => i.VmId), Is.EqualTo(new[] { 103, 105 }), "supprimer le snapshot d'un modèle reste possible");
            });
        }

        void OnZfs_WhenADiskIsOnAZfsPool_ShouldBeTrue()
        {
            GuestDisk[] disks = [new() { Key = "scsi0", Storage = "local-zfs" }, new() { Key = "ide2", Storage = "local-zfs", IsCdrom = true }];
            StorageSummary[] storages =
            [
                new() { DatacenterId = "dc", Storage = "local-zfs", Node = "n", Type = "zfspool" },
                new() { DatacenterId = "dc", Storage = "nfs", Node = "n", Type = "nfs" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.OnZfs(disks, storages), Is.True);
                Assert.That(SnapshotLastRules.OnZfs([new GuestDisk { Key = "scsi0", Storage = "nfs" }], storages), Is.False);
                Assert.That(SnapshotLastRules.OnZfs([new GuestDisk { Key = "ide2", Storage = "local-zfs", IsCdrom = true }], storages), Is.False, "un CD ne compte pas");
            });
        }

        void Last_ShouldPreferTheMarkedOneThenTheMostRecent()
        {
            var marked = new SnapshotDto { Name = "a", Created = _Noon, Latest = true };
            var newer = new SnapshotDto { Name = "b", Created = _Noon.AddHours(1) };

            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.Last([marked, newer]), Is.SameAs(marked));
                Assert.That(SnapshotLastRules.Last([marked with { Latest = false }, newer])!.Name, Is.EqualTo("b"));
                Assert.That(SnapshotLastRules.Last([]), Is.Null);
                Assert.That(SnapshotLastRules.Last(null), Is.Null);
            });
        }

        void Confirmed_ShouldAskTheVmNameForOneAndASentenceForSeveral() =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.Confirmed("compta2", ["compta2"], SnapshotLastAction.Rollback), Is.True);
                Assert.That(SnapshotLastRules.Confirmed("COMPTA2", ["compta2"], SnapshotLastAction.Rollback), Is.True, "casse libre, règle commune");
                Assert.That(SnapshotLastRules.Confirmed("revenir sur 2 VM", ["a", "b"], SnapshotLastAction.Rollback), Is.True);
                Assert.That(SnapshotLastRules.Confirmed("Revenir sur 2 VM", ["a", "b"], SnapshotLastAction.Rollback), Is.True, "majuscules indifférentes");
                Assert.That(SnapshotLastRules.Confirmed("revenir sur 2 VM", ["a", "b"], SnapshotLastAction.Delete), Is.False, "chaque geste a sa phrase");
                Assert.That(SnapshotLastRules.ConfirmText(["a", "b", "c"], SnapshotLastAction.Delete), Is.EqualTo("supprimer le dernier snapshot de 3 VM"));
            });

        void Header_ShouldNameTheLatestWithItsDateAndTime()
        {
            var header = SnapshotLastRules.Header(new SnapshotDto { Name = "avant-maj", Created = _Noon });

            Assert.Multiple(() =>
            {
                Assert.That(header, Does.StartWith("Dernier : avant-maj · 24/10 "));
                Assert.That(SnapshotLastRules.Header(null), Is.EqualTo(Messages.Snapshot_Last_NoneHeader));
            });
        }

        void Unavailable_ShouldGiveTheReasonWhenThereIsNoSnapshotOrNoReadYet() =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.Unavailable(null), Is.EqualTo(Messages.Snapshot_Last_Unread));
                Assert.That(SnapshotLastRules.Unavailable([]), Is.EqualTo(Messages.Snapshot_Last_None));
                Assert.That(SnapshotLastRules.Unavailable([new SnapshotDto { Name = "a" }]), Is.Null);
            });

        void Action_ShouldSayWhetherItRollsBackAndDeletes(SnapshotLastAction action, bool rolls, bool deletes) =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.RollsBack(action), Is.EqualTo(rolls));
                Assert.That(SnapshotLastRules.Deletes(action), Is.EqualTo(deletes));
            });

        void LatestName_WhenCurrentHasAParent_ShouldTakeThatParentEvenIfAnotherIsMoreRecentlyDated()
        {
            // Rollback to "a" then "b" taken before: "current" descends from "a", which is the last of the tree.
            var latest = SnapshotLastRules.LatestName([("a", null, _Noon), ("b", "a", _Noon.AddHours(1)), ("current", "a", null)]);

            Assert.That(latest, Is.EqualTo("a"));
        }

        void BeforeRollbackName_WhenTakenInTheSameMinute_ShouldAddASuffix() =>
            Assert.That(SnapshotLastRules.BeforeRollbackName(new DateTimeOffset(2026, 11, 2, 9, 5, 0, TimeSpan.Zero), ["avant-retour-0211-0905", "avant-retour-0211-0905-2"]),
                Is.EqualTo("avant-retour-0211-0905-3"));

        void BeforeRollbackName_WhenFree_ShouldUseDayMonthAndTime() =>
            Assert.That(SnapshotLastRules.BeforeRollbackName(new DateTimeOffset(2026, 11, 2, 9, 5, 0, TimeSpan.Zero), ["a"]), Is.EqualTo("avant-retour-0211-0905"));

        void LatestName_WhenCurrentIsMissing_ShouldTakeTheMostRecentlyDated() =>
            Assert.That(SnapshotLastRules.LatestName([("a", null, _Noon), ("b", "a", _Noon.AddHours(1))]), Is.EqualTo("b"));

        void LatestName_WhenCurrentPointsToAnUnknownParent_ShouldFallBackToTheMostRecentlyDated() =>
            Assert.That(SnapshotLastRules.LatestName([("a", null, _Noon), ("current", "fantôme", null)]), Is.EqualTo("a"));

        void LatestName_WhenThereIsNoSnapshot_ShouldBeNull() =>
            Assert.That(SnapshotLastRules.LatestName([("current", null, null)]), Is.Null);

        void SameAsSeen_WhenTheLatestChangedSinceTheWindow_ShouldBeFalse()
        {
            static SnapshotLastItemDto Item(int vmId, string snapshot) => new() { DatacenterId = "dc", VmId = vmId, Name = $"vm{vmId}", Snapshot = snapshot };
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotLastRules.SameAsSeen([Item(101, "a"), Item(102, "b")], [Item(102, "b"), Item(101, "a")]), Is.True, "même plan, autre ordre");
                Assert.That(SnapshotLastRules.SameAsSeen([Item(101, "a")], [Item(101, "pris-entre-temps")]), Is.False, "un snapshot pris entre-temps : refusé");
                Assert.That(SnapshotLastRules.SameAsSeen([Item(101, "a"), Item(102, "b")], [Item(101, "a")]), Is.False, "une VM sans snapshot depuis : refusé");
                Assert.That(SnapshotLastRules.SameAsSeen([], [Item(101, "a")]), Is.False, "plan non envoyé : refusé");
            });
        }
    }
}
