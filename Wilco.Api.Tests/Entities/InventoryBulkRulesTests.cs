using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class InventoryBulkRulesTests
{
    private static GuestSummary Guest(string name, string status, string datacenter = "dc-a", bool template = false, string? lockName = null) => new()
    {
        DatacenterId = datacenter, DatacenterName = datacenter, VmId = name.Length, Name = name, Status = status, IsTemplate = template, Lock = lockName
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeNames_WhenMoreThanThreeNodes_ShouldShowThreeThenPlusN", NodeNames_WhenMoreThanThreeNodes_ShouldShowThreeThenPlusN),
            ("Hidden_WhenACheckedVmIsFilteredOut_ShouldStillBeCountedAndNamed", Hidden_WhenACheckedVmIsFilteredOut_ShouldStillBeCountedAndNamed),
            ("HaEligible_WhenAddingATemplate_ShouldLeaveItOut", HaEligible_WhenAddingATemplate_ShouldLeaveItOut),
            ("IsAllowed_WhenAllCheckedVmsAreStopped_ShouldGreyTheStops", IsAllowed_WhenAllCheckedVmsAreStopped_ShouldGreyTheStops),
            ("IsAllowed_WhenAllCheckedVmsAlreadyRun_ShouldGreyStartButNotShutdown", IsAllowed_WhenAllCheckedVmsAlreadyRun_ShouldGreyStartButNotShutdown),
            ("SplitLocked_WhenATaskHoldsALock_ShouldSetTheGuestAside", SplitLocked_WhenATaskHoldsALock_ShouldSetTheGuestAside),
            ("Names_WhenMoreThanShown_ShouldCutWithPlusN", Names_WhenMoreThanShown_ShouldCutWithPlusN),
            ("GroupWarnings_WhenActionHasNoWarning_ShouldBeEmpty", GroupWarnings_WhenActionHasNoWarning_ShouldBeEmpty),
            ("CopyText_WhenSeveralVmsAreChecked_ShouldGiveOneLinePerVmWithNameNumberIpAndPlace", CopyText_WhenSeveralVmsAreChecked_ShouldGiveOneLinePerVmWithNameNumberIpAndPlace),
            ("Groups_ShouldListEachDatacenterInTabOrderWithItsOwnVms", Groups_ShouldListEachDatacenterInTabOrderWithItsOwnVms),
            ("IsAllowed_WhenOnlyTemplatesOrBusyVmsQualify_ShouldGreyTheButton", IsAllowed_WhenOnlyTemplatesOrBusyVmsQualify_ShouldGreyTheButton),
            ("Runnable_WhenSomeVmsAreAlreadyInTheState_ShouldKeepOnlyTheOthers", Runnable_WhenSomeVmsAreAlreadyInTheState_ShouldKeepOnlyTheOthers),
            ("""Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome (2, 0, "2 actions lancées.")""", () => Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome(2, 0, "2 actions lancées.")),
            ("""Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome (1, 0, "1 action lancée.")""", () => Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome(1, 0, "1 action lancée.")),
            ("""Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome (2, 1, "2 actions lancées. 1 en échec.")""", () => Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome(2, 1, "2 actions lancées. 1 en échec.")),
            ("""Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome (0, 2, "2 en échec.")""", () => Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome(0, 2, "2 en échec.")),
            ("HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown (0, null)", () => HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown(0, null)),
            ("""HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown (1, "dont 1 masquée")""", () => HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown(1, "dont 1 masquée")),
            ("""HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown (3, "dont 3 masquées")""", () => HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown(3, "dont 3 masquées")),
            ("HiddenTargets_WhenEverythingIsShown_ShouldAddNothingToTheWindow", HiddenTargets_WhenEverythingIsShown_ShouldAddNothingToTheWindow));

        void NodeNames_WhenMoreThanThreeNodes_ShouldShowThreeThenPlusN()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.NodeNames([]), Is.Empty);
                Assert.That(InventoryBulkRules.NodeNames(["pve-demo1"]), Is.EqualTo("pve-demo1"));
                Assert.That(InventoryBulkRules.NodeNames(["pve-demo1", "pve-demo2", "pve-demo1"]), Is.EqualTo("pve-demo1, pve-demo2"), "noms distincts");
                Assert.That(InventoryBulkRules.NodeNames(["a", "b", "c"]), Is.EqualTo("a, b, c"));
                Assert.That(InventoryBulkRules.NodeNames(["a", "b", "c", "d", "e"]), Is.EqualTo("a, b, c, + 2"));
            });
        }

        void Hidden_WhenACheckedVmIsFilteredOut_ShouldStillBeCountedAndNamed()
        {
            GuestSummary[] selected = [Guest("web-01", "running"), Guest("db-01", "running", "dc-b")];
            var hidden = InventoryBulkRules.Hidden(selected, g => g.Name == "web-01");

            Assert.Multiple(() =>
            {
                Assert.That(hidden.Select(g => g.Name), Is.EqualTo(new[] { "db-01" }));
                Assert.That(InventoryBulkRules.HiddenNote(hidden.Count), Is.EqualTo("dont 1 masquée"));
                Assert.That(InventoryBulkRules.HiddenTargets([.. hidden.Select(g => g.Name)]), Does.Contain("(1) : db-01"));
            });
        }

        void HaEligible_WhenAddingATemplate_ShouldLeaveItOut()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.HaEligible(Guest("tpl-debian", "stopped", template: true), adding: true), Is.False, "Proxmox refuse un modèle");
                Assert.That(InventoryBulkRules.HaEligible(Guest("web-01", "running"), adding: true), Is.True);
                Assert.That(InventoryBulkRules.HaEligible(Guest("web-01", "running") with { HaState = "started" }, adding: true), Is.False, "déjà sous HA");
                Assert.That(InventoryBulkRules.HaEligible(Guest("web-01", "running") with { HaState = "started" }, adding: false), Is.True);
            });
        }

        void IsAllowed_WhenAllCheckedVmsAreStopped_ShouldGreyTheStops()
        {
            GuestSummary[] stopped = [Guest("web-01", "stopped"), Guest("db-01", "stopped")];
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Start, stopped), Is.True);
                Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Shutdown, stopped), Is.False);
                Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Reboot, stopped), Is.False);
            });
        }

        void IsAllowed_WhenAllCheckedVmsAlreadyRun_ShouldGreyStartButNotShutdown()
        {
            GuestSummary[] running = [Guest("web-01", "running"), Guest("web-02", "running")];
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Start, running), Is.False);
                Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Shutdown, running), Is.True);
            });
        }

        void SplitLocked_WhenATaskHoldsALock_ShouldSetTheGuestAside()
        {
            var (free, locked) = InventoryBulkRules.SplitLocked([Guest("web01", "running"), Guest("db01", "running", lockName: "backup")]);
            Assert.Multiple(() =>
            {
                Assert.That(free.Select(g => g.Name), Is.EqualTo(new[] { "web01" }));
                Assert.That(locked.Select(g => g.Name), Is.EqualTo(new[] { "db01" }));
            });
        }

        void Names_WhenMoreThanShown_ShouldCutWithPlusN()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.Names(["a", "b", "c"], 3), Is.EqualTo("a\nb\nc"), "un objet par ligne");
                Assert.That(InventoryBulkRules.Names(["a", "b", "c", "d", "e"], 3), Is.EqualTo("a\nb\nc\n+2"));
            });
        }

        void GroupWarnings_WhenActionHasNoWarning_ShouldBeEmpty()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryBulkRules.GroupWarnings(PowerAction.Start), Is.Empty);
                Assert.That(InventoryBulkRules.GroupWarnings(PowerAction.Stop), Is.EqualTo(new[] { ActionWords.Warning(PowerAction.Stop, group: true) }));
            });
        }

        void CopyText_WhenSeveralVmsAreChecked_ShouldGiveOneLinePerVmWithNameNumberIpAndPlace()
        {
            var web = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "web-01", Node = "pve1", Status = "running" };
            var db = web with { VmId = 102, Name = "db-01", Node = "pve2", Status = "stopped" };
            var text = InventoryBulkRules.CopyText([web, db], g => g.VmId == 101 ? "10.0.0.5" : null);
            Assert.That(text, Is.EqualTo("web-01, 101, 10.0.0.5, Paris › pve1\ndb-01, 102, —, Paris › pve2"));
        }

        void Groups_ShouldListEachDatacenterInTabOrderWithItsOwnVms()
        {
            GuestSummary[] guests = [Guest("b1", "running", "dc-b"), Guest("a1", "running"), Guest("b2", "running", "dc-b")];

            var groups = InventoryBulkRules.Groups(guests, g => g.DatacenterId, g => g.Name, ["dc-a", "dc-b"]);

            Assert.That(groups, Is.EqualTo(new[] { new BulkTargetGroup("dc-a", 1, "a1"), new BulkTargetGroup("dc-b", 2, "b1\nb2") }));
        }

        void IsAllowed_WhenOnlyTemplatesOrBusyVmsQualify_ShouldGreyTheButton()
        {
            GuestSummary[] guests = [Guest("tpl", "stopped", template: true), Guest("web-01", "stopped", lockName: "backup")];
            Assert.That(InventoryBulkRules.IsAllowed(PowerAction.Start, guests), Is.False);
        }

        void Runnable_WhenSomeVmsAreAlreadyInTheState_ShouldKeepOnlyTheOthers()
        {
            GuestSummary[] guests = [Guest("web-01", "running"), Guest("web-02", "stopped"), Guest("tpl", "stopped", template: true)];
            Assert.That(InventoryBulkRules.Runnable(PowerAction.Start, guests).Select(g => g.Name), Is.EqualTo(new[] { "web-02" }));
        }

        void Summary_ShouldStayShortAndNameFailuresOnlyWhenThereAreSome(int succeeded, int failed, string expected) =>
            Assert.That(InventoryBulkRules.Summary(succeeded, failed), Is.EqualTo(expected));

        void HiddenNote_ShouldAgreeInNumberAndStaySilentWhenAllIsShown(int hidden, string? expected) =>
            Assert.That(InventoryBulkRules.HiddenNote(hidden), Is.EqualTo(expected));

        void HiddenTargets_WhenEverythingIsShown_ShouldAddNothingToTheWindow() =>
            Assert.That(InventoryBulkRules.HiddenTargets([]), Is.Null);
    }

    [Test]
    [SetCulture("fr-FR")]
    [SetUICulture("fr-FR")]
    public void LockedLeftOut_WhenGuestsAreLocked_ShouldNameThem() =>
        Assert.That(InventoryBulkRules.LockedLeftOut([Guest("db01", "running", lockName: "backup")]), Does.Contain("(1)").And.Contain("db01"));
}
