using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>"The whole cluster" migration plan simulated before launching.</summary>
[TestFixture]
public sealed class ClusterMigrationPlannerTests
{
    private const long Gib = 1L << 30;
    private static readonly Dictionary<string, IReadOnlyList<string>> _NoRefusal = new();
    private static readonly ClusterPlanOptions _Defaults = new(ReservePercent: 5, WarningPercent: 80);

    private static IReadOnlyDictionary<string, string> NoneUnavailable(string _) => new Dictionary<string, string>();

    private static PlacementNode Node(string name, long used, long total = 100 * Gib) => new(name, true, used, total);

    private static ClusterPlanGuest Guest(int id, string node, long used, bool running = true, string? ha = null, IReadOnlyList<string>? local = null) =>
        new(id, $"vm-{id}", GuestType.Qemu, node, running, running ? used : 0, used, ha,
            new EvacuationCandidate(id, running, running ? used : 0, used, null, _NoRefusal, local ?? []));

    private static ClusterPlanDto Plan(IReadOnlyList<string> order, IReadOnlyList<PlacementNode> nodes, IReadOnlyList<ClusterPlanGuest> guests,
        ClusterPlanOptions? options = null) =>
        ClusterMigrationPlanner.Plan(order, nodes, guests, NoneUnavailable, options ?? _Defaults, haMaster: "n3");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_WhenVmsComeBackAfterAStep_ShouldCountThemAsArrivingOnTheirNode", Plan_WhenVmsComeBackAfterAStep_ShouldCountThemAsArrivingOnTheirNode),
            ("Plan_WhenServersStopTogether_ShouldEmptyTheWholeGroupElsewhereBeforeAnyVmComesBack", Plan_WhenServersStopTogether_ShouldEmptyTheWholeGroupElsewhereBeforeAnyVmComesBack),
            ("Plan_WhenVmsKeptElsewhereUsedLessThanAllocated_ShouldFreeOnlyTheirRealUseOnTheSource", Plan_WhenVmsKeptElsewhereUsedLessThanAllocated_ShouldFreeOnlyTheirRealUseOnTheSource),
            ("Plan_WhenHaVmsFindNoRoomUnderTheCeiling_ShouldStillCountTheirRamOnTheOtherNodes", Plan_WhenHaVmsFindNoRoomUnderTheCeiling_ShouldStillCountTheirRamOnTheOtherNodes),
            ("Plan_WhenSecondStepEmptiesTheNodeThatReceivedTheFirst_ShouldAddItsVmsRamAndPeak", Plan_WhenSecondStepEmptiesTheNodeThatReceivedTheFirst_ShouldAddItsVmsRamAndPeak),
            ("Plan_WhenRoomEverywhere_ShouldBeFeasibleWithOneStepPerServer", Plan_WhenRoomEverywhere_ShouldBeFeasibleWithOneStepPerServer),
            ("Plan_WhenVmsKeptWhereTheyWent_ShouldCarryRamToTheNextSteps", Plan_WhenVmsKeptWhereTheyWent_ShouldCarryRamToTheNextSteps),
            ("Plan_WhenEveryTargetHasUnreadableRam_ShouldSayRamUnreadableNotNoRoom", Plan_WhenEveryTargetHasUnreadableRam_ShouldSayRamUnreadableNotNoRoom),
            ("Plan_WhenStoppedVmIsLeft_ShouldNotMoveItNorCountItAmongThoseThatLeave", Plan_WhenStoppedVmIsLeft_ShouldNotMoveItNorCountItAmongThoseThatLeave),
            ("Plan_WhenNodeUsedIncludesCache_ShouldAddOnlyTheHostFootprintOfTheGuests", Plan_WhenNodeUsedIncludesCache_ShouldAddOnlyTheHostFootprintOfTheGuests),
            ("Plan_WhenVmFitsNowhere_ShouldBeImpossibleAtItsStepAndSuggestShutdown", Plan_WhenVmFitsNowhere_ShouldBeImpossibleAtItsStepAndSuggestShutdown),
            ("Plan_WhenVmUnderHa_ShouldPlanItToItsTargetLikeTheOthers", Plan_WhenVmUnderHa_ShouldPlanItToItsTargetLikeTheOthers),
            ("Plan_WhenNonMigratableVm_ShouldRefuseByDefaultOrShutItDownWhenChosen", Plan_WhenNonMigratableVm_ShouldRefuseByDefaultOrShutItDownWhenChosen),
            ("Plan_WhenTargetAboveHealthThreshold_ShouldUseReserveAndStayAllowed", Plan_WhenTargetAboveHealthThreshold_ShouldUseReserveAndStayAllowed),
            ("Plan_WhenStepVmsAreAllStopped_ShouldSayItAndPeakOnTheBusiestNode", Plan_WhenStepVmsAreAllStopped_ShouldSayItAndPeakOnTheBusiestNode),
            ("Plan_WhenStoppedVmWithoutCompatibleStorageAndCephHasRoom_ShouldMoveItsDiskToCephAndMigrateIt", Plan_WhenStoppedVmWithoutCompatibleStorageAndCephHasRoom_ShouldMoveItsDiskToCephAndMigrateIt),
            ("Plan_WhenVmChosenToShutDownDuringItsStep_ShouldBecomeFeasible", Plan_WhenVmChosenToShutDownDuringItsStep_ShouldBecomeFeasible),
            ("Plan_WhenStoppedVmWithoutCompatibleStorageAndCephLacksRoom_ShouldLeaveItByDefault", Plan_WhenStoppedVmWithoutCompatibleStorageAndCephLacksRoom_ShouldLeaveItByDefault),
            ("Plan_WhenLocalDisksAboveThreshold_ShouldDefaultToShutdownAndSortBySize", Plan_WhenLocalDisksAboveThreshold_ShouldDefaultToShutdownAndSortBySize),
            ("Plan_WhenLocalDiskAndMigrateChosen_ShouldMoveItWithItsDisks", Plan_WhenLocalDiskAndMigrateChosen_ShouldMoveItWithItsDisks),
            ("Plan_WhenOrderChanged_ShouldFollowItAndMoveTheBlockedStep", Plan_WhenOrderChanged_ShouldFollowItAndMoveTheBlockedStep),
            ("Plan_WhenAllStoppedVmsAreLeft_ShouldOnlyMoveTheRunningOnes", Plan_WhenAllStoppedVmsAreLeft_ShouldOnlyMoveTheRunningOnes),
            ("Plan_WhenLocalDiskAndShutdownChosen_ShouldShutItDownWithoutBlocking", Plan_WhenLocalDiskAndShutdownChosen_ShouldShutItDownWithoutBlocking),
            ("Plan_WhenMoveOnlyAndLocalDiskShutdownChosen_ShouldKeepItRunningWithoutBlocking", Plan_WhenMoveOnlyAndLocalDiskShutdownChosen_ShouldKeepItRunningWithoutBlocking),
            ("Plan_WhenAdminLeavesTheStoppedVm_ShouldNotMoveItEvenIfCephHasRoom", Plan_WhenAdminLeavesTheStoppedVm_ShouldNotMoveItEvenIfCephHasRoom),
            ("Plan_WhenStoppedVmsAreNotChosen_ShouldMigrateThemByDefault", Plan_WhenStoppedVmsAreNotChosen_ShouldMigrateThemByDefault),
            ("Plan_WhenAdminPicksAnotherSharedStorage_ShouldKeepIt", Plan_WhenAdminPicksAnotherSharedStorage_ShouldKeepIt),
            ("Plan_WhenRamIsReadable_ShouldNeverFlagRamUnreadable", Plan_WhenRamIsReadable_ShouldNeverFlagRamUnreadable),
            ("Plan_WhenVmsKeptWhereTheyWent_ShouldNotCountAnyReturn", Plan_WhenVmsKeptWhereTheyWent_ShouldNotCountAnyReturn),
            ("Plan_WhenVmsKeptAndUnderHa_ShouldKeepThemWhereWilcoMovedThem", Plan_WhenVmsKeptAndUnderHa_ShouldKeepThemWhereWilcoMovedThem),
            ("Plan_WhenRunningVmIsInTheLeftList_ShouldStillMigrateIt", Plan_WhenRunningVmIsInTheLeftList_ShouldStillMigrateIt),
            ("Plan_WhenStoppedVmHasALocalDisk_ShouldKeepItsOwnSelectorNotTheStoppedList", Plan_WhenStoppedVmHasALocalDisk_ShouldKeepItsOwnSelectorNotTheStoppedList),
            ("Plan_WhenLocalDiskLockedAndShutdownChosen_ShouldStillBlock", Plan_WhenLocalDiskLockedAndShutdownChosen_ShouldStillBlock),
            ("Plan_WhenNoLocalDisk_ShouldNotOfferTheChoice", Plan_WhenNoLocalDisk_ShouldNotOfferTheChoice));

        // "Zone by zone": a1 and a2 stop together, then b1 and b2. Without groups (or single-server groups), the earlier plan,
        // field for field; with them, no server receives the VMs of its group, nothing comes back before the last one, and the RAM counts the group
        // empty.
        void Plan_WhenServersStopTogether_ShouldEmptyTheWholeGroupElsewhereBeforeAnyVmComesBack()
        {
            IReadOnlyList<PlacementNode> nodes = [Node("a1", 30 * Gib), Node("a2", 30 * Gib), Node("b1", 30 * Gib), Node("b2", 30 * Gib)];
            IReadOnlyList<ClusterPlanGuest> guests =
            [
                Guest(1, "a1", 10 * Gib), Guest(2, "a1", 10 * Gib, running: false), Guest(3, "a2", 20 * Gib, ha: "started"), Guest(4, "b1", 10 * Gib), Guest(5, "b2", 10 * Gib)
            ];
            string[] order = ["a1", "a2", "b1", "b2"];
            IReadOnlyList<IReadOnlyList<string>> zones = [["a1", "a2"], ["b1", "b2"]];
            static string Json(ClusterPlanDto plan) => System.Text.Json.JsonSerializer.Serialize(plan);

            var before = Plan(order, nodes, guests);
            var alone = ClusterMigrationPlanner.Plan(order, nodes, guests, NoneUnavailable, _Defaults, haMaster: "n3", groups: [["a1"], ["a2"], ["b1"], ["b2"]]);
            var together = ClusterMigrationPlanner.Plan(order, nodes, guests, NoneUnavailable, _Defaults, haMaster: "n3", groups: zones);
            // No room to empty b1 and b2 at once (a1 at 60 GB receives b1's VM, nothing fits any more for b2's); one after the other, yes.
            IReadOnlyList<PlacementNode> full = [Node("a1", 60 * Gib), Node("a2", 80 * Gib), Node("b1", 40 * Gib), Node("b2", 40 * Gib)];
            IReadOnlyList<ClusterPlanGuest> heavy = [Guest(4, "b1", 30 * Gib), Guest(5, "b2", 30 * Gib)];
            var tight = ClusterMigrationPlanner.Plan(order, full, heavy, NoneUnavailable, _Defaults, haMaster: "n3", groups: zones);
            ClusterPlanLoadDto Load(int step, string node) => together.Steps[step].Loads.Single(l => l.Node == node);

            Assert.Multiple(() =>
            {
                Assert.That(Json(alone), Is.EqualTo(Json(before)), "groupes d'un seul serveur : le plan d'avant");
                Assert.That(Json(ClusterMigrationPlanner.Plan(order, nodes, guests, NoneUnavailable, _Defaults, haMaster: "n3", groups: null)), Is.EqualTo(Json(before)));
                Assert.That(together.Steps.SelectMany(s => s.Guests.Where(g => g.Target is not null).Select(g => (s.Node, g.Target))),
                    Has.None.Matches<(string Node, string? Target)>(m => zones.Any(z => z.Contains(m.Node) && z.Contains(m.Target))), "jamais vers un serveur du même groupe");
                Assert.That(Load(0, "a2").Unavailable, Is.Not.Null, "a2 ne reçoit rien de a1 : il s'arrête avec lui");
                // Step 2 (a2): a1's VMs are still on b1 / b2 (10 GB running), nothing has come back.
                Assert.That(Load(1, "b1").MemUsed + Load(1, "b2").MemUsed, Is.EqualTo(70 * Gib), "la RAM de a1 est restée sur l'autre zone");
                Assert.That(together.Steps[1].Loads.Sum(l => l.Returned), Is.Zero, "aucun retour avant le dernier serveur du groupe");
                // Step 3 (b1): the whole group A has come back, each one home; the RAM is that of before.
                Assert.That((Load(2, "a1").Returned, Load(2, "a1").ReturnedStopped, Load(2, "a2").Returned), Is.EqualTo((2, 1, 1)));
                Assert.That((Load(2, "a1").MemUsed, Load(2, "a2").MemUsed, Load(2, "b2").MemUsed), Is.EqualTo((30 * Gib, 30 * Gib, 30 * Gib)));
                Assert.That(Load(2, "b2").Unavailable, Is.Not.Null, "b2 ne reçoit rien de b1");
                Assert.That(together.Verdict, Is.Not.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That((tight.Verdict, tight.BlockedStep), Is.EqualTo((ClusterPlanVerdict.Impossible, (int?)4)), "le groupe ne se vide pas d'un coup : dit à l'étape de son dernier serveur");
                Assert.That(Plan(order, full, heavy).Verdict, Is.Not.EqualTo(ClusterPlanVerdict.Impossible), "un serveur à la fois, la même charge tient");
            });
        }

        void Plan_WhenVmsComeBackAfterAStep_ShouldCountThemAsArrivingOnTheirNode()
        {
            // So VMs that come back to host 2 were not there: they count as arriving (blue).
            const long total = 15_600_000_000;
            IReadOnlyList<PlacementNode> nodes = [Node("pve-demo1", 10_500_000_000, total), Node("pve-demo2", 7_800_000_000, total), Node("pve-demo3", 5_800_000_000, total)];
            var counts = new Dictionary<string, int> { ["pve-demo1"] = 4, ["pve-demo2"] = 6, ["pve-demo3"] = 11 };
            var guests = new List<ClusterPlanGuest>();
            var id = 100;
            foreach (var (node, count) in counts)
            {
                for (var i = 0; i < count; i++)
                    guests.Add(Guest(++id, node, 300_000_000, running: i % 2 == 0, ha: "started"));
            }

            var plan = Plan(["pve-demo2", "pve-demo3", "pve-demo1"], nodes, guests);
            var demo2 = plan.Steps[1].Loads.Single(l => l.Node == "pve-demo2");
            var demo1 = plan.Steps[1].Loads.Single(l => l.Node == "pve-demo1");

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps[0].Loads.Sum(l => l.Returned), Is.Zero, "rien ne revient à la première étape");
                Assert.That(demo2.Returned, Is.EqualTo(6), "les 6 VM de demo2 sont revenues");
                Assert.That(demo2.ReturnedStopped, Is.EqualTo(3));
                Assert.That(demo2.MemReturned, Is.EqualTo(3 * 300_000_000L), "RAM des seules VM en marche");
                Assert.That(demo2.MemGuests + demo2.MemReturned, Is.EqualTo(3 * 300_000_000L), "plus aucune VM restée sur place sur demo2");
                Assert.That(demo1.Returned, Is.Zero, "demo1 n'a rien perdu : ses VM sont restées en vert");
                Assert.That(demo1.MemGuests, Is.EqualTo(2 * 300_000_000L));
                Assert.That(plan.Steps[2].Loads.Single(l => l.Node == "pve-demo3").Returned, Is.EqualTo(11));
                Assert.That(plan.Steps[2].Loads.Single(l => l.Node == "pve-demo2").Returned, Is.Zero, "demo2 est restée en vert à l'étape 3");
            });
        }

        void Plan_WhenHaVmsFindNoRoomUnderTheCeiling_ShouldStillCountTheirRamOnTheOtherNodes()
        {
            // 3 nodes of different sizes, 21 VMs under HA on Ceph, order 2-3-1, cap 50%: the RAM of the VMs that HA
            // moves for lack of room under the cap must not disappear (67 / 49 / 37 at the start, then 67 + 47 + 0: 37 points lost).
            IReadOnlyList<PlacementNode> nodes = [Node("pve-demo1", 0, 64 * Gib), Node("pve-demo2", 0, 96 * Gib), Node("pve-demo3", 0, 128 * Gib)];
            var counts = new Dictionary<string, int> { ["pve-demo1"] = 7, ["pve-demo2"] = 7, ["pve-demo3"] = 7 };
            var targetUsed = new Dictionary<string, long> { ["pve-demo1"] = 43 * Gib, ["pve-demo2"] = 47 * Gib, ["pve-demo3"] = 47 * Gib };
            var guests = new List<ClusterPlanGuest>();
            var id = 100;
            foreach (var (node, count) in counts)
            {
                for (var i = 0; i < count; i++)
                    guests.Add(Guest(++id, node, targetUsed[node] / count, ha: "started"));
            }

            nodes = [.. nodes.Select(n => n with { MemUsed = guests.Where(g => g.Node == n.Name).Sum(g => g.MemUsed) })];
            var total = nodes.Sum(n => n.MemUsed);

            var plan = Plan(["pve-demo2", "pve-demo3", "pve-demo1"], nodes, guests, _Defaults with { ReservePercent = 50 });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps.Select(s => s.Node), Is.EqualTo(new[] { "pve-demo2", "pve-demo3", "pve-demo1" }), "l'étape 1 est le premier nœud de l'ordre");
                foreach (var step in plan.Steps)
                {
                    Assert.That(step.Loads.Sum(l => l.MemUsed + l.MemAdded), Is.EqualTo(total), $"étape {step.Number} ({step.Node}) : RAM conservée");
                    Assert.That(step.Loads.Sum(l => l.Arriving), Is.EqualTo(7), $"étape {step.Number} : chaque VM a une destination");
                    // Before the next step, the VMs have come back: each target starts again from its RAM of today.
                    Assert.That(step.Loads.All(l => l.MemUsed == nodes.Single(n => n.Name == l.Node).MemUsed), Is.True, $"étape {step.Number} : VM revenues");
                }
            });
        }

        void Plan_WhenSecondStepEmptiesTheNodeThatReceivedTheFirst_ShouldAddItsVmsRamAndPeak()
        {
            // Three nodes of the same size emptied in the order pve-demo2, pve-demo3, pve-demo1: step 2 counts the RAM and the peak
            // of the VMs it brings back (never "+0 B · 11 VMs" or "at most 0%").
            const long total = 15_600_000_000;
            IReadOnlyList<PlacementNode> nodes = [Node("pve-demo1", 10_500_000_000, total), Node("pve-demo2", 7_800_000_000, total), Node("pve-demo3", 5_800_000_000, total)];
            var counts = new Dictionary<string, int> { ["pve-demo1"] = 4, ["pve-demo2"] = 6, ["pve-demo3"] = 11 };
            var guests = new List<ClusterPlanGuest>();
            var id = 100;
            foreach (var (node, count) in counts)
            {
                for (var i = 0; i < count; i++)
                    guests.Add(Guest(++id, node, 300_000_000, ha: "started"));
            }

            var plan = Plan(["pve-demo2", "pve-demo3", "pve-demo1"], nodes, guests);
            var sum = nodes.Sum(n => n.MemUsed);

            Assert.Multiple(() =>
            {
                foreach (var step in plan.Steps)
                {
                    var source = nodes.Single(n => n.Name == step.Node).MemUsed;
                    var system = source - guests.Where(g => g.Node == step.Node).Sum(g => g.MemUsed);
                    Assert.That(step.Loads.Sum(l => l.MemUsed + l.MemAdded) + system, Is.EqualTo(sum), $"étape {step.Number} ({step.Node}) : RAM conservée");
                    Assert.That(step.Loads.Sum(l => l.MemAdded), Is.EqualTo(counts[step.Node] * 300_000_000L), $"étape {step.Number} : RAM des VM qui partent");
                    Assert.That(step.Peak, Is.EqualTo(step.Loads.Max(ClusterMigrationPlanner.After)), $"étape {step.Number} : au plus");
                    Assert.That(step.Loads.All(l => l.MemGuests + l.MemReturned == counts[l.Node] * 300_000_000L), Is.True, $"étape {step.Number} : RAM des VM présentes");
                }
            });
        }

        void Plan_WhenRoomEverywhere_ShouldBeFeasibleWithOneStepPerServer()
        {
            var plan = Plan(["n1", "n2", "n3"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib), Node("n3", 20 * Gib)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n1", 5 * Gib), Guest(3, "n2", 4 * Gib), Guest(4, "n3", 1 * Gib, running: false)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(plan.Reason, Is.Null);
                Assert.That(plan.BlockedStep, Is.Null);
                Assert.That(plan.Steps.Select(s => (s.Number, s.Node)), Is.EqualTo(new[] { (1, "n1"), (2, "n2"), (3, "n3") }));
                // Step 1: both VMs leave, one to each other node (freest first), added RAM counted.
                Assert.That(plan.Steps[0].Leaving, Is.EqualTo(2));
                Assert.That(plan.Steps[0].Loads.Select(l => l.Node), Is.EqualTo(new[] { "n2", "n3" }));
                Assert.That(plan.Steps[0].Loads.Sum(l => l.MemAdded), Is.EqualTo(10 * Gib));
                Assert.That(plan.Steps[0].Guests.All(g => g.Migratable && g.Target is "n2" or "n3"), Is.True);
                // A stopped VM leaves without taking RAM.
                Assert.That(plan.Steps[2].Leaving, Is.EqualTo(1));
                Assert.That(plan.Steps[2].Loads.Sum(l => l.MemAdded), Is.Zero);
                Assert.That(plan.Nodes.Single(n => n.HaMaster).Node, Is.EqualTo("n3"));
                Assert.That(plan.CeilingPercent, Is.EqualTo(95));
                Assert.That(plan.Peak, Is.EqualTo(0.25).Within(0.001));
            });
        }

        void Plan_WhenVmsKeptElsewhereUsedLessThanAllocated_ShouldFreeOnlyTheirRealUseOnTheSource()
        {
            // n1: 40 GiB used, including a VM with 30 GiB allocated that occupies 6; the rest belongs to the host (system, Ceph).
            IReadOnlyList<PlacementNode> nodes = [Node("n1", 40 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)];
            ClusterPlanGuest vm = new(1, "vm-1", GuestType.Qemu, "n1", true, 6 * Gib, 30 * Gib, null,
                new EvacuationCandidate(1, true, 6 * Gib, 30 * Gib, null, _NoRefusal, []));

            var kept = Plan(["n1", "n2", "n3"], nodes, [vm], _Defaults with { KeepMoved = true });

            Assert.That(kept.Steps[1].Loads.Single(l => l.Node == "n1").MemUsed, Is.EqualTo(34 * Gib), "40 − 6, pas 40 − 30");
        }

        void Plan_WhenVmsKeptWhereTheyWent_ShouldCarryRamToTheNextSteps()
        {
            IReadOnlyList<PlacementNode> nodes = [Node("n1", 20 * Gib), Node("n2", 20 * Gib), Node("n3", 60 * Gib)];
            IReadOnlyList<ClusterPlanGuest> guests = [Guest(1, "n1", 10 * Gib), Guest(3, "n3", 1 * Gib)];

            var back = Plan(["n1", "n2", "n3"], nodes, guests);
            var kept = Plan(["n1", "n2", "n3"], nodes, guests, _Defaults with { KeepMoved = true });

            Assert.Multiple(() =>
            {
                // By default, each server gets its VMs back: step 2 does not see VM 1.
                Assert.That(back.Steps[1].Guests, Is.Empty);
                Assert.That(back.Steps[1].Loads.Single(l => l.Node == "n1").MemUsed, Is.EqualTo(20 * Gib));
                Assert.That(kept.KeepMoved, Is.True);
                // Variant: VM 1 stayed on n2, it leaves again at step 2; n1 has kept its freed RAM.
                Assert.That(kept.Steps[1].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 1 }));
                Assert.That(kept.Steps[1].Loads.Single(l => l.Node == "n1").MemUsed, Is.EqualTo(10 * Gib));
                Assert.That(kept.Steps[1].Guests.Single().Target, Is.EqualTo("n1"));
            });
        }

        void Plan_WhenEveryTargetHasUnreadableRam_ShouldSayRamUnreadableNotNoRoom()
        {
            // Token without Sys.Audit on /nodes, total RAM at 0: "21 VMs without room" was wrong, it is unreadable.
            var plan = Plan(["n1"], [Node("n1", 0, total: 0), Node("n2", 0, total: 0), Node("n3", 0, total: 0)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n1", 5 * Gib)]);

            var step = plan.Steps.Single();
            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That(step.RamUnreadable, Is.True);
                Assert.That(step.UnreadableNodes, Is.EqualTo(new[] { "n2", "n3" }));
                Assert.That(step.Reason, Does.Contain("illisible").And.Contain("n2\nn3"));
                Assert.That(step.Reason, Does.Not.Contain("sans place").And.Not.Contain("aucun nœud"));
                Assert.That(step.Reason!.Split(';'), Has.Length.EqualTo(1), "la même raison, une seule fois");
                Assert.That(step.ShutdownSuggestion, Is.Empty, "éteindre n'est pas la réponse à un droit manquant");
            });
        }

        void Plan_WhenStoppedVmIsLeft_ShouldNotMoveItNorCountItAmongThoseThatLeave()
        {
            var options = _Defaults with { StoppedStayVmIds = [2] };

            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n1", 0, running: false), Guest(3, "n1", 0, running: false)], options);

            var step = plan.Steps[0];
            Assert.Multiple(() =>
            {
                Assert.That(step.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible), "une VM laissée ne bloque pas");
                Assert.That(step.Leaving, Is.EqualTo(2));
                var left = step.Guests.Single(g => g.VmId == 2);
                Assert.That((left.Migratable, left.Target), Is.EqualTo((false, (string?)null)));
                Assert.That(step.Loads.Sum(l => l.ArrivingStopped), Is.EqualTo(1), "seule l'autre VM arrêtée arrive");
                Assert.That(plan.StoppedGuests.Single(g => g.VmId == 2).Stays, Is.True);
                Assert.That(plan.StoppedGuests.Single(g => g.VmId == 3).Stays, Is.False);
            });
        }

        void Plan_WhenNodeUsedIncludesCache_ShouldAddOnlyTheHostFootprintOfTheGuests()
        {
            // n1: 30 GiB used, including 20 GiB of cache and host that do not leave; the KVM VM uses 8 GiB of 16 allocated, the container
            // 2 GiB of 8: the target receives their footprint on the host, 16 GiB (VM: allocated RAM) + 2 GiB (container: used), not the cache.
            var vm = new ClusterPlanGuest(1, "vm-1", GuestType.Qemu, "n1", true, 8 * Gib, 16 * Gib, null,
                new EvacuationCandidate(1, true, 8 * Gib, 16 * Gib, null, _NoRefusal, []));
            var ct = new ClusterPlanGuest(2, "ct-2", GuestType.Lxc, "n1", true, 2 * Gib, 8 * Gib, null,
                new EvacuationCandidate(2, true, 2 * Gib, 8 * Gib, null, _NoRefusal, []));

            var plan = Plan(["n1"], [Node("n1", 30 * Gib), Node("n2", 10 * Gib)], [vm, ct]);

            var n2 = plan.Steps[0].Loads.Single(l => l.Node == "n2");
            Assert.Multiple(() =>
            {
                Assert.That(n2.MemUsed, Is.EqualTo(10 * Gib));
                Assert.That(n2.MemAdded, Is.EqualTo(18 * Gib));
                Assert.That(plan.Steps[0].Guests.Single(g => g.VmId == 1).MemTotal, Is.EqualTo(16 * Gib));
            });
        }

        void Plan_WhenVmFitsNowhere_ShouldBeImpossibleAtItsStepAndSuggestShutdown()
        {
            var plan = Plan(["n1", "n2", "n3"], [Node("n1", 70 * Gib), Node("n2", 50 * Gib), Node("n3", 70 * Gib)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n2", 40 * Gib)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That(plan.BlockedStep, Is.EqualTo(2));
                Assert.That(plan.Reason, Does.Contain("vm-2").And.Contain("n2"));
                Assert.That(plan.Steps[0].Verdict, Is.Not.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That(plan.Steps[1].Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That(plan.Steps[1].ShutdownSuggestion, Is.EqualTo(new[] { 2 }));
                // Nodes that receive nothing are shown greyed out, with their reason.
                Assert.That(plan.Steps[1].Targets.All(t => t.Idle), Is.True);
            });
        }

        void Plan_WhenVmUnderHa_ShouldPlanItToItsTargetLikeTheOthers()
        {
            var plan = Plan(["n1"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 30 * Gib)],
                [Guest(1, "n1", 4 * Gib, ha: "started"), Guest(2, "n1", 2 * Gib)]);

            var ha = plan.Steps[0].Guests.Single(g => g.VmId == 1);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(ha.Ha, Is.True);
                Assert.That(ha.Target, Is.EqualTo("n2"));
                Assert.That(ha.Reason, Is.Null, "évacuer, puis HA : plus de « par la HA, prévu »");
                Assert.That(ha.HaMoved, Is.False);
                Assert.That(plan.Steps[0].Loads.Single(l => l.Node == "n2").ArrivingByHa, Is.Zero, "migrée par Wilco, pas par la HA");
                Assert.That(plan.Steps[0].Guests.Single(g => g.VmId == 2).Reason, Is.Null);
            });
        }

        void Plan_WhenNonMigratableVm_ShouldRefuseByDefaultOrShutItDownWhenChosen()
        {
            IReadOnlyList<PlacementNode> nodes = [Node("n1", 10 * Gib), Node("n2", 10 * Gib)];
            IReadOnlyList<ClusterPlanGuest> guests = [Guest(1, "n1", 4 * Gib, local: ["hostpci0"])];

            var refused = Plan(["n1", "n2"], nodes, guests);
            var shutDown = Plan(["n1", "n2"], nodes, guests, _Defaults with { NonMigratable = MaintenanceNonMigratable.Shutdown });

            Assert.Multiple(() =>
            {
                Assert.That(refused.Verdict, Is.EqualTo(ClusterPlanVerdict.Impossible));
                Assert.That(refused.Steps[0].Reason, Does.Contain("vm-1").And.Contain("hostpci0"));
                // Cannot leave: shutting it down is not offered as for a VM without room.
                Assert.That(refused.Steps[0].ShutdownSuggestion, Is.Empty);
                Assert.That(shutDown.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(shutDown.Steps[0].ShutDown, Is.EqualTo(1));
            });
        }

        void Plan_WhenTargetAboveHealthThreshold_ShouldUseReserveAndStayAllowed()
        {
            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 76 * Gib), Node("n3", 76 * Gib)], [Guest(1, "n1", 10 * Gib)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Reserve));
                Assert.That(plan.BlockedStep, Is.Null);
                Assert.That(plan.Steps[0].Verdict, Is.EqualTo(ClusterPlanVerdict.Reserve));
                Assert.That(plan.Steps[0].Reason, Does.Contain("n2"));
                Assert.That(plan.Steps[1].Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(plan.Reason, Does.Contain("1"));
                Assert.That(plan.PeakNode, Is.EqualTo("n2"));
                Assert.That(plan.Peak, Is.EqualTo(0.86).Within(0.001));
            });
        }

        void Plan_WhenStepVmsAreAllStopped_ShouldSayItAndPeakOnTheBusiestNode()
        {
            // The 11 VMs of pve-demo3 read as off → "+0 B · 11 VMs" without a reason and "at most 0%".
            const long total = 15_600_000_000;
            IReadOnlyList<PlacementNode> nodes = [Node("pve-demo1", 10_500_000_000, total), Node("pve-demo2", 7_800_000_000, total), Node("pve-demo3", 5_800_000_000, total)];
            List<ClusterPlanGuest> guests = [.. Enumerable.Range(1, 11).Select(i => Guest(100 + i, "pve-demo3", 300_000_000, running: false, ha: "stopped"))];

            var step = Plan(["pve-demo3"], nodes, guests).Steps.Single();

            Assert.Multiple(() =>
            {
                Assert.That(step.Loads.Sum(l => l.MemAdded), Is.Zero);
                Assert.That(step.Loads.Sum(l => l.ArrivingStopped), Is.EqualTo(11), "les VM éteintes sont dites");
                Assert.That(step.Peak, Is.EqualTo(10_500_000_000d / total).Within(1e-9), "au plus : le nœud le plus chargé");
            });
        }

        void Plan_WhenStoppedVmWithoutCompatibleStorageAndCephHasRoom_ShouldMoveItsDiskToCephAndMigrateIt()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [StoppedOnZfs(1, 50, SharedStorage("nas", "nfs", 900), SharedStorage("ceph", "rbd", 100))]);

            var guest = plan.LocalDiskGuests.Single();
            Assert.Multiple(() =>
            {
                Assert.That(guest.Choice, Is.EqualTo(MaintenanceLocalDisks.MoveDisk));
                Assert.That(guest.MoveStorage, Is.EqualTo("ceph"));
                Assert.That(guest.DiskTargets.Select(t => t.Storage), Is.EqualTo(new[] { "ceph", "nas" }));
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.True, "le disque étant partagé, elle migre");
                Assert.That(plan.Steps[0].Guests.Single().Target, Is.EqualTo("n2"));
            });
        }

        void Plan_WhenVmChosenToShutDownDuringItsStep_ShouldBecomeFeasible()
        {
            var plan = Plan(["n1", "n2"], [Node("n1", 70 * Gib), Node("n2", 50 * Gib)], [Guest(2, "n2", 40 * Gib)],
                _Defaults with { ShutdownVmIds = [2] });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(plan.Steps[1].ShutDown, Is.EqualTo(1));
                Assert.That(plan.Steps[1].Guests.Single().ShutdownChosen, Is.True);
                Assert.That(plan.Steps[1].Loads.Sum(l => l.MemAdded), Is.Zero);
            });
        }

        void Plan_WhenStoppedVmWithoutCompatibleStorageAndCephLacksRoom_ShouldLeaveItByDefault()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [StoppedOnZfs(1, 50, SharedStorage("nas", "nfs", 900), SharedStorage("ceph", "rbd", 10))]);

            var guest = plan.LocalDiskGuests.Single();
            Assert.Multiple(() =>
            {
                Assert.That(guest.Choice, Is.EqualTo(MaintenanceLocalDisks.Shutdown));
                Assert.That(guest.MoveStorage, Is.Null);
                Assert.That(guest.DiskTargets.Single(t => t.Storage == "ceph").Safe, Is.False);
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.False);
            });
        }

        void Plan_WhenLocalDisksAboveThreshold_ShouldDefaultToShutdownAndSortBySize()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 40 * Gib)],
                [OnLocalDisk(1, "n1", 2 * Gib, disk: 50 * Gib), OnLocalDisk(2, "n1", 2 * Gib, disk: 200 * Gib)], _Defaults with { LocalDiskMigrateMax = 100 * Gib });

            Assert.Multiple(() =>
            {
                Assert.That(plan.LocalDiskGuests.Select(g => (g.VmId, g.Choice)),
                    Is.EqualTo(new[] { (2, MaintenanceLocalDisks.Shutdown), (1, MaintenanceLocalDisks.Migrate) }));
                Assert.That(plan.Steps[0].Guests.Single(g => g.VmId == 2).ShutdownChosen, Is.True);
                Assert.That(plan.Steps[0].Guests.Single(g => g.VmId == 1).Migratable, Is.True);
            });
        }

        void Plan_WhenLocalDiskAndMigrateChosen_ShouldMoveItWithItsDisks()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [OnLocalDisk(1, "n1", 4 * Gib)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.LocalDiskGuests.Single().Choice, Is.EqualTo(MaintenanceLocalDisks.Migrate));
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.True);
                Assert.That(plan.Steps[0].Guests.Single().Target, Is.EqualTo("n2"));
            });
        }

        void Plan_WhenOrderChanged_ShouldFollowItAndMoveTheBlockedStep()
        {
            IReadOnlyList<PlacementNode> nodes = [Node("n1", 70 * Gib), Node("n2", 50 * Gib), Node("n3", 70 * Gib)];
            IReadOnlyList<ClusterPlanGuest> guests = [Guest(2, "n2", 40 * Gib)];

            var plan = Plan(["n2", "n3", "n1"], nodes, guests);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps.Select(s => s.Node), Is.EqualTo(new[] { "n2", "n3", "n1" }));
                Assert.That(plan.BlockedStep, Is.EqualTo(1));
            });
        }

        void Plan_WhenAllStoppedVmsAreLeft_ShouldOnlyMoveTheRunningOnes()
        {
            var options = _Defaults with { StoppedStayVmIds = [2, 3] };

            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n1", 0, running: false), Guest(3, "n1", 0, running: false)], options);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps[0].Leaving, Is.EqualTo(1));
                Assert.That(plan.Steps[0].Loads.Sum(l => l.ArrivingStopped), Is.Zero);
            });
        }

        void Plan_WhenLocalDiskAndShutdownChosen_ShouldShutItDownWithoutBlocking()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [OnLocalDisk(1, "n1", 4 * Gib)], ShutDown(1));

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible));
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.False);
                Assert.That(plan.Steps[0].Guests.Single().ShutdownChosen, Is.True);
            });
        }

        void Plan_WhenMoveOnlyAndLocalDiskShutdownChosen_ShouldKeepItRunningWithoutBlocking()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [OnLocalDisk(1, "n1", 4 * Gib)], ShutDown(1) with { MoveOnly = true });

            Assert.Multiple(() =>
            {
                Assert.That(plan.Verdict, Is.EqualTo(ClusterPlanVerdict.Feasible), "ni bloquée ni en question");
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.False, "elle reste sur son serveur");
                Assert.That(plan.Steps[0].Guests.Single().ShutdownChosen, Is.False, "jamais éteinte : le serveur ne redémarre pas");
            });
        }

        void Plan_WhenAdminLeavesTheStoppedVm_ShouldNotMoveItEvenIfCephHasRoom()
        {
            var options = _Defaults with { LocalDisks = new Dictionary<int, MaintenanceLocalDisks> { [1] = MaintenanceLocalDisks.Shutdown } };

            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [StoppedOnZfs(1, 50, SharedStorage("ceph", "rbd", 100))], options);

            Assert.Multiple(() =>
            {
                Assert.That(plan.LocalDiskGuests.Single().MoveStorage, Is.Null);
                Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.False);
            });
        }

        void Plan_WhenStoppedVmsAreNotChosen_ShouldMigrateThemByDefault()
        {
            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib)],
                [Guest(1, "n1", 5 * Gib), Guest(2, "n1", 0, running: false), Guest(3, "n1", 0, running: false)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps[0].Leaving, Is.EqualTo(3));
                Assert.That(plan.StoppedGuests.Select(g => (g.VmId, g.Stays)), Is.EqualTo(new[] { (2, false), (3, false) }));
            });
        }

        void Plan_WhenAdminPicksAnotherSharedStorage_ShouldKeepIt()
        {
            var options = _Defaults with
            {
                LocalDisks = new Dictionary<int, MaintenanceLocalDisks> { [1] = MaintenanceLocalDisks.MoveDisk },
                LocalDiskStorages = new Dictionary<int, string> { [1] = "nas" }
            };

            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [StoppedOnZfs(1, 50, SharedStorage("nas", "nfs", 900), SharedStorage("ceph", "rbd", 100))], options);

            Assert.That(plan.LocalDiskGuests.Single().MoveStorage, Is.EqualTo("nas"));
        }

        void Plan_WhenRamIsReadable_ShouldNeverFlagRamUnreadable()
        {
            var plan = Plan(["n1"], [Node("n1", 10 * Gib), Node("n2", 94 * Gib)], [Guest(1, "n1", 5 * Gib)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Steps.Single().RamUnreadable, Is.False);
                Assert.That(plan.Steps.Single().ShutdownSuggestion, Is.EqualTo(new[] { 1 }), "sans place pour de vrai");
            });
        }

        void Plan_WhenVmsKeptWhereTheyWent_ShouldNotCountAnyReturn()
        {
            IReadOnlyList<PlacementNode> nodes = [Node("n1", 20 * Gib), Node("n2", 20 * Gib), Node("n3", 60 * Gib)];
            IReadOnlyList<ClusterPlanGuest> guests = [Guest(1, "n1", 10 * Gib), Guest(3, "n3", 1 * Gib)];

            var plan = Plan(["n1", "n2", "n3"], nodes, guests, _Defaults with { KeepMoved = true });

            Assert.That(plan.Steps.SelectMany(s => s.Loads).Sum(l => l.Returned), Is.Zero, "elles ne reviennent pas : rien en bleu de plus");
        }

        void Plan_WhenVmsKeptAndUnderHa_ShouldKeepThemWhereWilcoMovedThem()
        {
            var plan = Plan(["n1", "n2"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [Guest(1, "n1", 10 * Gib, ha: "started")],
                _Defaults with { KeepMoved = true });

            Assert.That(plan.Steps[1].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 1 }), "migrée par Wilco : la sortie de la maintenance HA ne la rappelle pas");
        }

        void Plan_WhenRunningVmIsInTheLeftList_ShouldStillMigrateIt()
        {
            var options = _Defaults with { StoppedStayVmIds = [1] };

            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib)], [Guest(1, "n1", 5 * Gib)], options);

            Assert.That(plan.Steps[0].Guests.Single().Migratable, Is.True);
        }

        void Plan_WhenStoppedVmHasALocalDisk_ShouldKeepItsOwnSelectorNotTheStoppedList()
        {
            var plan = Plan(["n1", "n2"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib)],
                [OnLocalDisk(2, "n1", 0) with { Running = false }, Guest(3, "n1", 0, running: false)]);

            Assert.That(plan.StoppedGuests.Select(g => g.VmId), Is.EqualTo(new[] { 3 }));
        }

        void Plan_WhenLocalDiskLockedAndShutdownChosen_ShouldStillBlock()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [OnLocalDisk(1, "n1", 4 * Gib, locked: "backup")], ShutDown(1));

            Assert.That(plan.Steps[0].Guests.Single().ShutdownChosen, Is.False);
        }

        void Plan_WhenNoLocalDisk_ShouldNotOfferTheChoice()
        {
            var plan = Plan(["n1"], [Node("n1", 20 * Gib), Node("n2", 20 * Gib)], [Guest(1, "n1", 4 * Gib)]);

            Assert.That(plan.LocalDiskGuests, Is.Empty);
        }
    }

    private static ClusterPlanGuest OnLocalDisk(int id, string node, long used, string? locked = null, long disk = 32 * Gib) =>
        new(id, $"vm-{id}", GuestType.Qemu, node, true, used, used, null,
            new EvacuationCandidate(id, true, used, used, null, _NoRefusal, [], LocalStorages: ["local-lvm"], Locked: locked, LocalDiskLargest: disk,
                LocalDiskTotal: disk));

    private static ClusterPlanOptions ShutDown(int vmId) => _Defaults with { LocalDisks = new Dictionary<int, MaintenanceLocalDisks> { [vmId] = MaintenanceLocalDisks.Shutdown } };

    private static StorageSummary SharedStorage(string id, string type, long freeGib) => new()
    {
        DatacenterId = "dc", Storage = id, Node = "n1", Type = type, Shared = true, Active = true, Content = "images", Total = 1000 * Gib, Used = (1000 - freeGib) * Gib
    };

    /// <summary>Stopped VM on local ZFS, which n2 refuses (no ZFS): its disk can go to a shared storage.</summary>
    private static ClusterPlanGuest StoppedOnZfs(int id, long diskGib, params StorageSummary[] shared) =>
        new(id, $"vm-{id}", GuestType.Qemu, "n1", false, 0, 4 * Gib, null,
            new EvacuationCandidate(id, false, 0, 4 * Gib, new HashSet<string> { "n1" },
                new Dictionary<string, IReadOnlyList<string>> { ["n2"] = ["Arrêtée, disque local sur zfs : aucun stockage du même type"] }, [],
                LocalStorages: ["zfs"], LocalDiskLargest: diskGib * Gib, LocalDiskTotal: diskGib * Gib),
            new StoppedDiskMove(["n2"], diskGib * Gib, shared));

    [Test]
    public void Plan_WhenASnapshotWasTakenSinceThePlanShown_ShouldKeepTheVmAndNameIt()
    {
        var guest = Guest(101, "n1", 4 * Gib);
        guest = guest with { Candidate = guest.Candidate with { Snapshots = ["avant-maj", "nuit"] } };
        ClusterPlanDto With(IReadOnlyList<string> seen) => Plan(["n1", "n2", "n3"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)], [guest],
            _Defaults with { DeleteSnapshots = true, SnapshotsSeen = new Dictionary<int, IReadOnlyList<string>> { [101] = seen } });

        var known = With(["avant-maj", "nuit"]).Steps[0].Guests.Single();
        var late = With(["avant-maj"]).Steps[0].Guests.Single();

        Assert.Multiple(() =>
        {
            Assert.That((known.Target, late.Target), Is.EqualTo((known.Target ?? "un nœud", (string?)null)));
            Assert.That(known.Snapshots, Is.EqualTo(new[] { "avant-maj", "nuit" }), "nommés : ce sont eux qui partent avec le lancement");
            Assert.That(late.Reason, Does.Contain("nuit").And.Not.Contain("avant-maj"));
        });
    }

    [Test]
    public void Plan_WhenTheSnapshotsOfOneVmAreGivenUp_ShouldMoveThatOneAlone()
    {
        ClusterPlanGuest[] guests = [.. new[] { 101, 102 }.Select(id => Guest(id, "n1", 2 * Gib)).Select(g => g with { Candidate = g.Candidate with { Snapshots = ["avant-maj"] } })];

        var moved = Plan(["n1", "n2", "n3"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)], guests,
            _Defaults with { DeleteSnapshotVmIds = [101], SnapshotsSeen = new Dictionary<int, IReadOnlyList<string>> { [101] = ["avant-maj"] } }).Steps[0].Guests;

        Assert.That(moved.Select(g => (g.VmId, g.Target is not null)), Is.EquivalentTo(new[] { (101, true), (102, false) }));
    }

    /// <summary>Snapshots kept: the VM stays with its disks, on while the servers are only emptied, shut down when they restart; nothing blocks.</summary>
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void Plan_WhenTheSnapshotsAreKept_ShouldLeaveTheVmOnItsServerWithoutBlocking(bool moveOnly, bool shutDown)
    {
        var vm = Guest(101, "n1", 2 * Gib);
        vm = vm with { Candidate = vm.Candidate with { Snapshots = ["avant-maj"], LocalStorages = ["local-lvm"] } };

        var plan = Plan(["n1", "n2", "n3"], [Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)], [vm],
            _Defaults with { MoveOnly = moveOnly, LocalDisks = new Dictionary<int, MaintenanceLocalDisks> { [101] = MaintenanceLocalDisks.Shutdown } });
        var left = plan.Steps[0].Guests.Single();

        Assert.Multiple(() =>
        {
            Assert.That(left.Target, Is.Null);
            Assert.That(left.ShutdownChosen, Is.EqualTo(shutDown));
            Assert.That(plan.Steps[0].Verdict, Is.Not.EqualTo(ClusterPlanVerdict.Impossible), plan.Steps[0].Reason);
        });
    }
}
