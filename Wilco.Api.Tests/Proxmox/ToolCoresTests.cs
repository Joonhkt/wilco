using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class ToolCoresTests
{
    private const long Gib = 1L << 30;
    private static readonly Dictionary<string, IReadOnlyList<string>> _NoRefusal = new();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Capacity_WhenBiggestNodeCannotBeAbsorbed_ShouldReportIt", Capacity_WhenBiggestNodeCannotBeAbsorbed_ShouldReportIt),
            ("DiskMove_Retained_ShouldOnlyKeepDisksStillMovableToATargetPresentOnTheirNode", DiskMove_Retained_ShouldOnlyKeepDisksStillMovableToATargetPresentOnTheirNode),
            ("EvacuationTargets_WhenGuestsUseLessThanConfigured_ShouldShowTheTargetUnderTheThresholdThePlanKept", EvacuationTargets_WhenGuestsUseLessThanConfigured_ShouldShowTheTargetUnderTheThresholdThePlanKept),
            ("Evacuation_WhenAVmHasNoRoomUnderTheReserve_ShouldStayUnlessMovedAnywayThenGoToTheFreestHostBeyondTheReserve", Evacuation_WhenAVmHasNoRoomUnderTheReserve_ShouldStayUnlessMovedAnywayThenGoToTheFreestHostBeyondTheReserve),
            ("Evacuation_WhenSeveralVmsCompeteForTheSameHostBeyondTheReserve_ShouldNameItOnlyForTheVmItHolds", Evacuation_WhenSeveralVmsCompeteForTheSameHostBeyondTheReserve_ShouldNameItOnlyForTheVmItHolds),
            ("ForcePercents_WhenOtherVmsReturnFirst_ShouldCountThemInTheArrivalPercent", ForcePercents_WhenOtherVmsReturnFirst_ShouldCountThemInTheArrivalPercent),
            ("Evacuation_WhenNoHostHoldsTheVmEvenBeyondTheReserve_ShouldKeepSayingNoNode", Evacuation_WhenNoHostHoldsTheVmEvenBeyondTheReserve_ShouldKeepSayingNoNode),
            ("Evacuation_WhenTheOnlyTargetIsFull_ShouldStillMoveStoppedGuestsAndNameTheFullHost", Evacuation_WhenTheOnlyTargetIsFull_ShouldStillMoveStoppedGuestsAndNameTheFullHost),
            ("Evacuation_ShouldHonourProxmoxRefusalsAndLocalResources", Evacuation_ShouldHonourProxmoxRefusalsAndLocalResources),
            ("Evacuation_WhenAHostIsExcludedFromThePlan_ShouldReplanOnTheOthersAndKeepWhatNoLongerFits", Evacuation_WhenAHostIsExcludedFromThePlan_ShouldReplanOnTheOthersAndKeepWhatNoLongerFits),
            ("Evacuation_WhenTheKnownTargetsAreFullAndOthersUnknown_ShouldSayBoth", Evacuation_WhenTheKnownTargetsAreFullAndOthersUnknown_ShouldSayBoth),
            ("Evacuation_WhenNoTargetHasStats_ShouldSayTheRamOfTheTargetsIsUnknownInsteadOfInsufficient", Evacuation_WhenNoTargetHasStats_ShouldSayTheRamOfTheTargetsIsUnknownInsteadOfInsufficient),
            ("DeleteSource_WhenTheVmHasSnapshots_ShouldKeepTheSource", DeleteSource_WhenTheVmHasSnapshots_ShouldKeepTheSource),
            ("Upid_WhenPbsFormat_ShouldSkipTaskCounter", Upid_WhenPbsFormat_ShouldSkipTaskCounter),
            ("Evacuation_WhenMovedAnywayButNoHostHoldsTheVmPhysically_ShouldStillRefuse", Evacuation_WhenMovedAnywayButNoHostHoldsTheVmPhysically_ShouldStillRefuse),
            ("Evacuation_WhenTheOnlyTargetIsInMaintenance_ShouldKeepTheGuestSayingWhy", Evacuation_WhenTheOnlyTargetIsInMaintenance_ShouldKeepTheGuestSayingWhy),
            ("Evacuation_WhenNoRoom_ShouldKeepGuestWithReason", Evacuation_WhenNoRoom_ShouldKeepGuestWithReason),
            ("LoadSentence_ShouldSumUpTheEvacuationInOneSentenceWithoutZeroRamNoise", LoadSentence_ShouldSumUpTheEvacuationInOneSentenceWithoutZeroRamNoise),
            ("DiskMove_Targets_ShouldBeActiveDiskStoragesPresentOnEveryNodeExceptTheSource", DiskMove_Targets_ShouldBeActiveDiskStoragesPresentOnEveryNodeExceptTheSource),
            ("""Updates_ShouldClassifyKernelAndCeph ("proxmox-kernel-6.14.11-2-pve-signed", true, false)""", () => Updates_ShouldClassifyKernelAndCeph("proxmox-kernel-6.14.11-2-pve-signed", true, false)),
            ("""Updates_ShouldClassifyKernelAndCeph ("ceph-common", false, true)""", () => Updates_ShouldClassifyKernelAndCeph("ceph-common", false, true)),
            ("""Updates_ShouldClassifyKernelAndCeph ("librbd1", false, true)""", () => Updates_ShouldClassifyKernelAndCeph("librbd1", false, true)),
            ("""Updates_ShouldClassifyKernelAndCeph ("pve-manager", false, false)""", () => Updates_ShouldClassifyKernelAndCeph("pve-manager", false, false)),
            ("CephShares_WhenOnePoolHasTargetRatio_ShouldKeepRealUsageOfTheOthers", CephShares_WhenOnePoolHasTargetRatio_ShouldKeepRealUsageOfTheOthers),
            ("Evacuation_ShouldSpreadByFreeRamAndAccountForPreviousPlacements", Evacuation_ShouldSpreadByFreeRamAndAccountForPreviousPlacements),
            ("Evacuation_WhenATargetIsInMaintenance_ShouldNeverPlaceAGuestThere", Evacuation_WhenATargetIsInMaintenance_ShouldNeverPlaceAGuestThere),
            ("Evacuation_WhenAVmCannotLeaveForAnotherReason_ShouldNeverBeOfferedToMoveAnyway", Evacuation_WhenAVmCannotLeaveForAnotherReason_ShouldNeverBeOfferedToMoveAnyway),
            ("Evacuation_WhenStoppedGuest_ShouldNeedNoRam", Evacuation_WhenStoppedGuest_ShouldNeedNoRam),
            ("Evacuation_WhenSomeTargetsHaveNoStats_ShouldPlaceOnTheKnownOnesOnly", Evacuation_WhenSomeTargetsHaveNoStats_ShouldPlaceOnTheKnownOnesOnly),
            ("Evacuation_WhenTheReturnTargetHasNoStats_ShouldSayItsRamIsUnknown", Evacuation_WhenTheReturnTargetHasNoStats_ShouldSayItsRamIsUnknown),
            ("CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo (12, 3, 1.0, 512)", () => CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(12, 3, 1.0, 512)),
            ("CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo (12, 3, 0.25, 128)", () => CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(12, 3, 0.25, 128)),
            ("CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo (3, 3, 0.1, 16)", () => CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(3, 3, 0.1, 16)),
            ("CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo (12, 3, 0.0, 16)", () => CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(12, 3, 0.0, 16)),
            ("CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo (0, 3, 1.0, 0)", () => CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(0, 3, 1.0, 0)),
            ("""OsType_ShouldRecognizeLinuxNames ("ubuntu-web", true)""", () => OsType_ShouldRecognizeLinuxNames("ubuntu-web", true)),
            ("""OsType_ShouldRecognizeLinuxNames ("srv-debian-12", true)""", () => OsType_ShouldRecognizeLinuxNames("srv-debian-12", true)),
            ("""OsType_ShouldRecognizeLinuxNames ("win-test-01", false)""", () => OsType_ShouldRecognizeLinuxNames("win-test-01", false)),
            ("OsType_ShouldRecognizeCloudInitDrive", OsType_ShouldRecognizeCloudInitDrive));

        void Capacity_WhenBiggestNodeCannotBeAbsorbed_ShouldReportIt()
        {
            NodeSummary Node(string name, long used) => new()
            {
                DatacenterId = "dc", DatacenterName = "dc", Name = name, Status = "online", CpuCores = 8, MemUsed = used, MemTotal = 64 * Gib
            };
            GuestSummary Vm(int id, string node, long used) => new()
            {
                DatacenterId = "dc", DatacenterName = "dc", VmId = id, Node = node, Status = "running", CpuCores = 16, MemUsed = used, MemTotal = used * 2
            };

            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 50 * Gib), Node("n2", 50 * Gib)],
                [Vm(1, "n1", 40 * Gib), Vm(2, "n2", 40 * Gib)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False);
                Assert.That(nodes.All(n => !n.LossAbsorbable), Is.True);
                Assert.That(nodes[0].CpuOvercommit, Is.EqualTo(2));
                Assert.That(findings, Has.Some.Contains("n1"));
            });
        }

        void DiskMove_Retained_ShouldOnlyKeepDisksStillMovableToATargetPresentOnTheirNode()
        {
            StorageSummary[] storages = [Storage("ceph", "n1"), Storage("ceph", "n2"), Storage("lvm", "n1")];
            DiskMoveCandidate[] current =
            [
                new(100, "n1", Disk("scsi0", "old")),
                new(101, "n2", Disk("scsi0", "ceph")),
                new(102, "n1", Disk("ide2", "old", movable: false)),
                new(103, "n2", Disk("scsi0", "old"))
            ];
            (int, string)[] requested = [(100, "scsi0"), (100, "scsi0"), (101, "scsi0"), (102, "ide2"), (104, "scsi0"), (100, "scsi1")];

            var toCeph = DiskMoveRules.Retained(requested, current, storages, "ceph");
            var toLvm = DiskMoveRules.Retained([(100, "scsi0"), (103, "scsi0")], current, storages, "lvm");

            Assert.Multiple(() =>
            {
                Assert.That(toCeph.Select(d => (d.VmId, d.Disk.Key)), Is.EqualTo(new[] { (100, "scsi0") }),
                    "doublon lancé une fois ; déjà sur la cible, non déplaçable, VM disparue, disque disparu : écartés");
                Assert.That(toLvm.Select(d => d.VmId), Is.EqualTo(new[] { 100 }), "la VM 103 est sur n2, où lvm n'existe pas");
            });
        }

        void EvacuationTargets_WhenGuestsUseLessThanConfigured_ShouldShowTheTargetUnderTheThresholdThePlanKept()
        {
            // pve1 evacuated: 3 VMs using 7.5 GiB out of 15 allocated (footprint on the host); n2 receives everything and stays under 90% according
            // to the plan.
            var nodes = new[] { new PlacementNode("n1", true, 30 * Gib, 64 * Gib), new PlacementNode("n2", true, 40 * Gib, 64 * Gib) };
            var plan = EvacuationPlanner.Plan("n1", nodes, [Guest(1, 6 * Gib), Guest(2, 6 * Gib), Guest(3, 3 * Gib)], 10);
            var memory = new Dictionary<int, (long Used, long Max)> { [1] = (3 * Gib, 6 * Gib), [2] = (3 * Gib, 6 * Gib), [3] = (3 * Gib / 2, 3 * Gib) };

            var targets = global::Entities.Services.MaintenancePlanner.Targets("n1",
                nodes.Select(n => new global::Entities.Services.MaintenanceNodeLoad(n.Name, n.Online, n.MemUsed, n.MemTotal)), [],
                plan.Select(d => (d.Target!, global::Entities.Services.MaintenancePlanner.ArrivalMemory(memory[d.VmId].Used, memory[d.VmId].Max), true)));

            var target = targets.Single();
            Assert.Multiple(() =>
            {
                Assert.That(plan.All(d => d.Target == "n2"), Is.True);
                Assert.That((double)(target.MemUsed + target.MemAdded) / target.MemTotal, Is.LessThanOrEqualTo(0.90), "seuil du plan respecté à l'affichage");
                Assert.That(global::Entities.Services.MaintenancePlanner.ArrivalMemory(0, 12 * Gib), Is.EqualTo(12 * Gib), "RAM utilisée inconnue : la configurée");
            });
        }

        void ForcePercents_WhenOtherVmsReturnFirst_ShouldCountThemInTheArrivalPercent()
        {
            // Back onto n1 (64 GiB, 30 used, 20% reserve = 51.2 GiB usable): 10 and 8 GiB fit, the last one (4 GiB) has 3.2 GiB free.
            // The announced % counts the first two (81%), not the last one alone (53%): it says the same thing as "free".
            var node = new PlacementNode("n1", true, 30 * Gib, 64 * Gib);
            EvacuationCandidate[] guests = [Guest(1, 10 * Gib), Guest(2, 8 * Gib), Guest(3, 4 * Gib)];

            var percents = EvacuationPlanner.ForcePercents(node, guests, 20);
            var fits = EvacuationPlanner.ForcePercents(node, [Guest(1, 10 * Gib)], 20);

            Assert.Multiple(() =>
            {
                Assert.That(percents, Is.EqualTo(new Dictionary<int, int> { [3] = 81 }), "(30 + 10 + 8 + 4) / 64");
                Assert.That(fits, Is.Empty, "tout tient : rien à proposer");
            });
        }

        void Evacuation_WhenSeveralVmsCompeteForTheSameHostBeyondTheReserve_ShouldNameItOnlyForTheVmItHolds()
        {
            // pve-demo1: 3 VMs of 14 GiB, none within the reserve; n2 only holds one by going past the reserve, n3 none. The reason names
            // the host only for the VM that has "Move anyway", the others say "no node".
            PlacementNode[] nodes = [new("n1", true, 50 * Gib, 64 * Gib), new("n2", true, 40 * Gib, 64 * Gib), new("n3", true, 52 * Gib, 64 * Gib)];
            EvacuationCandidate[] guests = [Guest(1, 14 * Gib), Guest(2, 14 * Gib), Guest(3, 14 * Gib)];

            var plan = EvacuationPlanner.Plan("n1", nodes, guests, 20).ToDictionary(d => d.VmId);
            var offered = EvacuationPlanner.ForceTargets("n1", nodes, guests, 20);
            var freeText = DisplayFormat.Amounts([MemoryBudget.Usable(64 * Gib, 20) - 40 * Gib, 0L]).Replace(" + ", " / ", StringComparison.Ordinal);
            var culture = System.Globalization.CultureInfo.CurrentCulture;

            Assert.Multiple(() =>
            {
                Assert.That(offered, Is.EqualTo(new Dictionary<int, string> { [1] = "n2" }), "un seul bouton : n2 ne tient que la première");
                Assert.That(plan.Values.All(d => d.Target is null), Is.True, "aucune ne part sous la réserve");
                Assert.That(plan[1].Reasons, Does.Contain(string.Format(culture, Messages.Placement_NoRoomUnderReserve, DisplayFormat.Amount(14 * Gib), freeText, "n2")));
                foreach (var id in new[] { 2, 3 })
                {
                    Assert.That(plan[id].Reasons, Does.Contain(string.Format(culture, Messages.Placement_NoRoomAnywhere, DisplayFormat.Amount(14 * Gib), freeText)),
                        $"VM {id} : sans bouton, aucun hôte nommé");
                    Assert.That(plan[id].Reasons.Any(r => r.Contains("n2", StringComparison.Ordinal)), Is.False, $"VM {id} : n2 jamais nommé");
                }
            });
        }

        void Evacuation_WhenAVmHasNoRoomUnderTheReserve_ShouldStayUnlessMovedAnywayThenGoToTheFreestHostBeyondTheReserve()
        {
            // n2 and n3: 64 GiB, 20% reserve (51.2 GiB usable). A 30 GiB VM fits nowhere within the reserve, but fits physically.
            PlacementNode[] nodes = [new("n1", true, 40 * Gib, 64 * Gib), new("n2", true, 30 * Gib, 64 * Gib), new("n3", true, 28 * Gib, 64 * Gib)];
            EvacuationCandidate[] guests = [Guest(1, 30 * Gib)];

            var kept = EvacuationPlanner.Plan("n1", nodes, guests, 20);
            var moved = EvacuationPlanner.Plan("n1", nodes, guests, 20, forced: new HashSet<int> { 1 });
            var offered = EvacuationPlanner.ForceTargets("n1", nodes, guests, 20);

            Assert.Multiple(() =>
            {
                Assert.That(kept.Single().Target, Is.Null, "sous la réserve : elle reste");
                Assert.That(kept.Single().Reasons, Has.Some.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Placement_NoRoomUnderReserve,
                    DisplayFormat.Amount(30 * Gib), DisplayFormat.Amounts([(long)(MemoryBudget.Usable(64 * Gib, 20) - 30 * Gib), (long)(MemoryBudget.Usable(64 * Gib, 20) - 28 * Gib)]).Replace(" + ", " / ", StringComparison.Ordinal),
                    "n3")), "une seule ligne pour les deux hôtes, l'hôte qui la tient en passant la réserve est nommé");
                Assert.That(moved.Single().Target, Is.EqualTo("n3"), "l'hôte le plus libre, réserve ignorée");
                Assert.That(offered, Is.EqualTo(new Dictionary<int, string> { [1] = "n3" }), "l'aperçu propose cet hôte");
            });
        }

        void Evacuation_WhenNoHostHoldsTheVmEvenBeyondTheReserve_ShouldKeepSayingNoNode()
        {
            // 40 GiB fit neither within the reserve nor physically (n2: 64 GiB with 40 taken): "no node", with no host quoted.
            PlacementNode[] nodes = [new("n1", true, 10 * Gib, 64 * Gib), new("n2", true, 40 * Gib, 64 * Gib), new("n3", true, 40 * Gib, 64 * Gib)];

            var reasons = EvacuationPlanner.Plan("n1", nodes, [Guest(1, 40 * Gib)], 20, forced: new HashSet<int> { 1 }).Single().Reasons;
            var unforced = EvacuationPlanner.Plan("n1", nodes, [Guest(1, 40 * Gib)], 20).Single().Reasons;

            Assert.Multiple(() =>
            {
                Assert.That(reasons, Has.Some.StartsWith(DisplayFormat.Amount(40 * Gib)));
                Assert.That(reasons.Concat(unforced), Has.None.Contains("n2"), "aucun hôte cité : rien ne la tient, même réserve ignorée");
                Assert.That(reasons.Concat(unforced), Has.None.Contains("n3"));
            });
        }

        void Evacuation_WhenTheOnlyTargetIsFull_ShouldStillMoveStoppedGuestsAndNameTheFullHost()
        {
            // pve1 at 86%: stopped VMs refused for "Not enough RAM", without a host name.
            var stopped = new EvacuationCandidate(3, false, 0, 4 * Gib, null, _NoRefusal, []);
            var plan = EvacuationPlanner.Plan("n2", [new PlacementNode("pve1", true, 55 * Gib, 64 * Gib)], [Guest(1, 4 * Gib), stopped], 10)
                .OrderBy(d => d.VmId).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(plan[0].Target, Is.Null, "VM en marche : place insuffisante");
                Assert.That(plan[0].Reasons, Is.EqualTo(new[]
                {
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Placement_NoRoomOnNode, DisplayFormat.Amount(4 * Gib), "pve1",
                        DisplayFormat.Amount(MemoryBudget.Usable(64 * Gib, 10) - 55 * Gib))
                }));
                Assert.That(plan[1].Target, Is.EqualTo("pve1"), "VM arrêtée : part sans condition de RAM");
            });
        }

        void Evacuation_ShouldHonourProxmoxRefusalsAndLocalResources()
        {
            var refused = new EvacuationCandidate(1, true, 1 * Gib, 2 * Gib, null,
                new Dictionary<string, IReadOnlyList<string>> { ["n2"] = ["Stockage absent du nœud : zfs-fast"] }, []);
            var pinned = new EvacuationCandidate(2, true, 1 * Gib, 2 * Gib, null, _NoRefusal, ["hostpci0"]);

            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 0, 64 * Gib)], [refused, pinned], 10).ToDictionary(d => d.VmId);

            Assert.Multiple(() =>
            {
                Assert.That(plan[1].Target, Is.Null);
                Assert.That(plan[1].Reasons.Single(), Does.Contain("zfs-fast"));
                Assert.That(plan[2].Target, Is.Null);
                Assert.That(plan[2].Reasons.Single(), Does.Contain("hostpci0"));
            });
        }

        void Evacuation_WhenAHostIsExcludedFromThePlan_ShouldReplanOnTheOthersAndKeepWhatNoLongerFits()
        {
            // n2 excluded by a click: the plan goes to n3 alone (10% reserve: 57.6 GiB free minus 40 used = 17.6); the second
            // 12 GiB VM no longer fits: it stays, the reason says there is an excluded node.
            var unavailable = global::Entities.Services.MaintenancePlanner.WithExcluded(new Dictionary<string, string>(), ["n2"], "n1");

            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 0, 64 * Gib), new PlacementNode("n3", true, 40 * Gib, 64 * Gib)],
                [Guest(1, 12 * Gib), Guest(2, 12 * Gib)], 10, unavailable).OrderBy(d => d.VmId).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(plan[0].Target, Is.EqualTo("n3"));
                Assert.That(plan[1].Target, Is.Null, "ne tient plus : non migrable");
                Assert.That(plan[1].Reasons, Does.Contain("n2 : exclu du plan"));
            });
        }

        void Evacuation_WhenTheKnownTargetsAreFullAndOthersUnknown_ShouldSayBoth()
        {
            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("blind", true, 0, 0), new PlacementNode("n3", true, 57 * Gib, 64 * Gib)],
                [Guest(1, 4 * Gib)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Single().Target, Is.Null);
                Assert.That(plan.Single().Reasons, Is.EqualTo(new[]
                {
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Placement_NoRoomUnderReserve, DisplayFormat.Amount(4 * Gib),
                        DisplayFormat.Amount(MemoryBudget.Usable(64 * Gib, 10) - 57 * Gib), "n3"),
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Placement_SomeTargetsRamUnknown, ObjectList.Block("blind"))
                }));
            });
        }

        void Evacuation_WhenNoTargetHasStats_ShouldSayTheRamOfTheTargetsIsUnknownInsteadOfInsufficient()
        {
            // Token without Sys.Audit on the nodes, the targets come back without maxmem.
            var stopped = new EvacuationCandidate(3, false, 0, 4 * Gib, null, _NoRefusal, []);
            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 0, 0), new PlacementNode("n3", true, 0, 0)],
                [Guest(1, 8 * Gib), Guest(2, 1 * Gib), stopped], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Select(d => d.Target), Is.All.Null, "une cible inconnue n'est jamais choisie, même pour une VM arrêtée");
                Assert.That(plan.Select(d => d.Reasons), Is.All.EqualTo(new[] { Messages.Placement_TargetsRamUnknown }));
                Assert.That(plan.SelectMany(d => d.Reasons), Has.None.Contains("RAM insuffisante"));
            });
        }

        void DeleteSource_WhenTheVmHasSnapshots_ShouldKeepTheSource()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskMoveRules.DeleteSource(true, hasSnapshots: true), Is.False);
                Assert.That(DiskMoveRules.DeleteSource(true, hasSnapshots: false), Is.True);
                Assert.That(DiskMoveRules.DeleteSource(false, hasSnapshots: false), Is.False);
                Assert.That(DiskMoveRules.SourceKept(true, hasSnapshots: true), Is.True, "à dire sur l'étape");
                Assert.That(DiskMoveRules.SourceKept(false, hasSnapshots: true), Is.False);
                Assert.That(DiskMoveRules.SourceKept(true, hasSnapshots: false), Is.False);
                Assert.That(DiskMoveRules.SnapshotsToDelete(true, hasSnapshots: true, ["a", "b"]), Is.EqualTo(new[] { "a", "b" }), "supprimés d'abord si choisi");
                Assert.That(DiskMoveRules.SnapshotsToDelete(false, hasSnapshots: true, ["a"]), Is.Empty, "gardés sinon");
                // The API validates the retyped name again before deleting the snapshots.
                Assert.That(DiskMoveRules.SnapshotsConfirmed(true, hasSnapshots: true, "", "web-01", 101), Is.False, "nom absent : refusé");
                Assert.That(DiskMoveRules.SnapshotsConfirmed(true, hasSnapshots: true, "web-02", "web-01", 101), Is.False, "autre nom : refusé");
                Assert.That(DiskMoveRules.SnapshotsConfirmed(true, hasSnapshots: true, "web-01", "web-01", 101), Is.True);
                Assert.That(DiskMoveRules.SnapshotsConfirmed(true, hasSnapshots: true, "101", "web-01", 101), Is.True, "le n° vaut le nom");
                Assert.That(DiskMoveRules.SnapshotsConfirmed(false, hasSnapshots: true, "", "web-01", 101), Is.True, "snapshots gardés : rien à retaper");
                Assert.That(DiskMoveRules.SnapshotsConfirmed(true, hasSnapshots: false, "", "web-01", 101), Is.True, "pas de snapshot : rien à retaper");
                // Never a snapshot the person has not seen.
                Assert.That(DiskMoveRules.SnapshotsSeen(true, ["a", "b"], ["b", "a"]), Is.True, "mêmes snapshots, autre ordre");
                Assert.That(DiskMoveRules.SnapshotsSeen(true, ["a"], ["a", "pris-entre-temps"]), Is.False, "un snapshot ajouté : refusé");
                Assert.That(DiskMoveRules.SnapshotsSeen(true, [], ["a"]), Is.False, "liste non envoyée : refusé");
                Assert.That(DiskMoveRules.SnapshotsSeen(true, ["a", "b"], ["a"]), Is.False, "un snapshot disparu : refusé");
                Assert.That(DiskMoveRules.SnapshotsSeen(false, [], ["a"]), Is.True, "snapshots gardés");
                Assert.That(DiskMoveRules.SnapshotsSeen(true, ["a"], []), Is.False, "plus aucun snapshot depuis l'ouverture : refusé");
                // "Delete the disk" refuses a template, like the interface.
                Assert.That(DiskMoveRules.RemoveRefusal(new GuestDisk { Key = "scsi1" }, template: true), Does.Contain("scsi1"), "disque d'un modèle : refusé");
                Assert.That(DiskMoveRules.RemoveRefusal(new GuestDisk { Key = "scsi1" }, template: false), Is.Null, "disque de données d'une VM");
                Assert.That(DiskMoveRules.RemoveRefusal(new GuestDisk { Key = "ide2", IsCdrom = true }, template: false), Is.Not.Null, "lecteur CD");
                Assert.That(DiskMoveRules.RemoveRefusal(new GuestDisk { Key = "rootfs" }, template: false), Is.Not.Null, "rootfs d'un conteneur");
                // The detached volume must be gone from the configuration after the unusedN is deleted.
                GuestDisk[] left = [new() { Key = "scsi0", Storage = "local-lvm", Volume = "vm-1-disk-0" }, new() { Key = "unused2", Storage = "local-lvm", Volume = "vm-1-disk-2", IsUnused = true }];
                Assert.That(DiskMoveRules.UnusedHolding(left, "local-lvm:vm-1-disk-2").Select(d => d.Key), Is.EqualTo(new[] { "unused2" }), "volume resté en unusedN");
                Assert.That(DiskMoveRules.UnusedHolding(left, "local-lvm:vm-1-disk-0"), Is.Empty, "un disque attaché n'est pas un unusedN");
                Assert.That(DiskMoveRules.UnusedHolding(left, null), Is.Empty);
                // The same name on three storages; only the volume on the storage of the removed disk is designated, never the name alone.
                GuestDisk[] same =
                [
                    new() { Key = "unused0", Storage = "local-lvm", Volume = "vm-141055-disk-0", IsUnused = true },
                    new() { Key = "unused1", Storage = "ceph-test", Volume = "vm-141055-disk-0", IsUnused = true },
                    new() { Key = "unused2", Storage = "ceph-test3", Volume = "vm-141055-disk-0", IsUnused = true }
                ];
                Assert.That(DiskMoveRules.UnusedHolding(same, "ceph-test3:vm-141055-disk-0").Select(d => d.Key), Is.EqualTo(new[] { "unused2" }), "stockage du disque retiré");
                Assert.That(DiskMoveRules.UnusedHolding(same, "vm-141055-disk-0"), Is.Empty, "le nom seul ne désigne aucun volume");
                Assert.That(DiskMoveRules.UnusedHolding([.. same, same[2] with { Key = "unused3" }], "ceph-test3:vm-141055-disk-0"), Has.Count.EqualTo(2), "doublon : rendu tel quel, refusé par l'appelant");
                // Unused volume deleted by its trash icon, without detaching; only if it is the only one holding its volume.
                Assert.That(DiskMoveRules.UnusedRemovalFor(same, "unused1", "ceph-test:vm-141055-disk-0"), Is.EqualTo(UnusedRemoval.Destroy), "seul porteur : détruit");
                Assert.That(DiskMoveRules.UnusedRemovalFor(same, "unused0", "ceph-test:vm-141055-disk-0"), Is.EqualTo(UnusedRemoval.Gone), "la clé porte un autre volume : rien");
                Assert.That(DiskMoveRules.UnusedRemovalFor(same, "unused9", "ceph-test:vm-141055-disk-0"), Is.EqualTo(UnusedRemoval.Gone), "clé disparue : rien");
                Assert.That(DiskMoveRules.UnusedRemovalFor(same, "unused1", null), Is.EqualTo(UnusedRemoval.Gone));
                Assert.That(DiskMoveRules.UnusedRemovalFor([.. same, same[1] with { Key = "unused3" }], "unused1", "ceph-test:vm-141055-disk-0"), Is.EqualTo(UnusedRemoval.Shared), "doublon unusedN : refus");
                Assert.That(DiskMoveRules.UnusedRemovalFor([.. same, same[1] with { Key = "scsi1", IsUnused = false }], "unused1", "ceph-test:vm-141055-disk-0"), Is.EqualTo(UnusedRemoval.Shared), "volume encore attaché : refus");
                Assert.That(DiskMoveRules.UnusedRemovalFor(left, "scsi0", "local-lvm:vm-1-disk-0"), Is.EqualTo(UnusedRemoval.Gone), "un disque attaché n'est pas un unusedN");
            });
        }

        void Upid_WhenPbsFormat_ShouldSkipTaskCounter()
        {
            const string value = "UPID:pbs:000004E4:00001235:00000001:6720F0A1:garbage_collection:backup:wilco@pbs!wilco:";

            Assert.That(Upid.TryParse(value, out var upid), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(upid!.Type, Is.EqualTo("garbage_collection"));
                Assert.That(upid.Id, Is.EqualTo("backup"));
                Assert.That(upid.User, Is.EqualTo("wilco@pbs!wilco"));
                Assert.That(upid.StartTime, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(0x6720F0A1)));
            });
        }

        void Evacuation_WhenMovedAnywayButNoHostHoldsTheVmPhysically_ShouldStillRefuse()
        {
            // 40 GiB of VMs on 64 GiB hosts already at 30 and 28 GiB: even without a reserve, physical RAM is lacking.
            PlacementNode[] nodes = [new("n1", true, 60 * Gib, 64 * Gib), new("n2", true, 30 * Gib, 64 * Gib), new("n3", true, 28 * Gib, 64 * Gib)];
            EvacuationCandidate[] guests = [Guest(1, 40 * Gib)];

            var moved = EvacuationPlanner.Plan("n1", nodes, guests, 20, forced: new HashSet<int> { 1 });

            Assert.Multiple(() =>
            {
                Assert.That(moved.Single().Target, Is.Null);
                Assert.That(EvacuationPlanner.ForceTargets("n1", nodes, guests, 20), Is.Empty, "pas d'hôte proposé : seuls « l'éteindre » et « arrêter » restent");
            });
        }

        void Evacuation_WhenTheOnlyTargetIsInMaintenance_ShouldKeepTheGuestSayingWhy()
        {
            var unavailable = new Dictionary<string, string> { ["n2"] = "en maintenance HA" };

            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 0, 64 * Gib)], [Guest(1, 4 * Gib)], 10, unavailable);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Single().Target, Is.Null);
                Assert.That(plan.Single().Reasons, Is.EqualTo(new[] { "n2 : en maintenance HA" }));
            });
        }

        void LoadSentence_ShouldSumUpTheEvacuationInOneSentenceWithoutZeroRamNoise()
        {
            var stoppedOnly = Wilco.Api.Services.MaintenanceService.LoadSentence(0, 1, true, "0 o", "10 Go", 20);
            var nothing = Wilco.Api.Services.MaintenanceService.LoadSentence(0, 0, true, "0 o", "10 Go", 20);
            var mixed = Wilco.Api.Services.MaintenanceService.LoadSentence(4, 1, true, "12 Go", "30 Go", 20);
            Assert.Multiple(() =>
            {
                Assert.That(stoppedOnly, Is.EqualTo(Messages.Maintenance_Check_LoadOnlyStopped_One), "pas de « 0 VM : 0 o »");
                Assert.That(nothing, Is.EqualTo(Messages.Maintenance_Check_LoadNothing));
                Assert.That(mixed, Does.StartWith("5 ").And.Contain("12 Go").And.Contain("30 Go"), "total, RAM et place dans une phrase");
                Assert.That(mixed.Count(c => c == '.'), Is.EqualTo(1), "une seule phrase");
            });
        }

        void Evacuation_WhenNoRoom_ShouldKeepGuestWithReason()
        {
            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 50 * Gib, 64 * Gib)], [Guest(1, 16 * Gib)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Single().Target, Is.Null);
                Assert.That(plan.Single().Reasons, Is.Not.Empty);
            });
        }

        void DiskMove_Targets_ShouldBeActiveDiskStoragesPresentOnEveryNodeExceptTheSource()
        {
            StorageSummary[] storages =
            [
                Storage("ceph", "n1"), Storage("ceph", "n2"), Storage("local-lvm", "n1"), Storage("nfs", "n1", content: "backup"),
                Storage("old", "n1"), Storage("old", "n2"), Storage("off", "n1", active: false), Storage("off", "n2", active: false)
            ];

            Assert.That(DiskMoveRules.Targets(storages, "old", ["n1", "n2"]), Is.EqualTo(new[] { "ceph" }));
        }

        void Updates_ShouldClassifyKernelAndCeph(string package, bool kernel, bool ceph)
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpdatesAnalyzer.IsKernel(package), Is.EqualTo(kernel));
                Assert.That(UpdatesAnalyzer.IsCeph(package), Is.EqualTo(ceph));
            });
        }

        void CephShares_WhenOnePoolHasTargetRatio_ShouldKeepRealUsageOfTheOthers()
        {
            // Raw capacity 400: the pool without a ratio keeps its 90 (22.5%), the pool with a ratio takes the rest (77.5%), not 100% / 0%.
            var shares = CephPgCalculator.Shares([(0.6, 10), (null, 90)], 400);
            Assert.That(shares, Is.EqualTo(new[] { 0.775, 0.225 }).Within(1e-9));

            var byUsage = CephPgCalculator.Shares([(null, 25), (null, 75)], 400);
            Assert.That(byUsage, Is.EqualTo(new[] { 0.25, 0.75 }));
        }

        void Evacuation_ShouldSpreadByFreeRamAndAccountForPreviousPlacements()
        {
            // Two equal targets: the first VM goes to one, the next must go to the other.
            var plan = EvacuationPlanner.Plan("n1",
                [new PlacementNode("n1", true, 40 * Gib, 64 * Gib), new PlacementNode("n2", true, 20 * Gib, 64 * Gib), new PlacementNode("n3", true, 20 * Gib, 64 * Gib)],
                [Guest(1, 16 * Gib), Guest(2, 16 * Gib)], 10);

            Assert.That(plan.Select(d => d.Target).Distinct().Count(), Is.EqualTo(2));
        }

        void Evacuation_WhenATargetIsInMaintenance_ShouldNeverPlaceAGuestThere()
        {
            // n2 has the most room, but it is in maintenance (it is going to shut down): everything goes to n3.
            var unavailable = new Dictionary<string, string> { ["n2"] = "en maintenance (« Maintenance de n2 »)" };

            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 0, 64 * Gib), new PlacementNode("n3", true, 20 * Gib, 64 * Gib)],
                [Guest(1, 4 * Gib), Guest(2, 4 * Gib)], 10, unavailable);

            Assert.That(plan.Select(d => d.Target), Is.All.EqualTo("n3"));
        }

        void Evacuation_WhenAVmCannotLeaveForAnotherReason_ShouldNeverBeOfferedToMoveAnyway()
        {
            PlacementNode[] nodes = [new("n1", true, 10 * Gib, 64 * Gib), new("n2", true, 1 * Gib, 64 * Gib)];
            var withLocalDisk = new EvacuationCandidate(1, true, 4 * Gib, 4 * Gib, null, _NoRefusal, ["hostpci0"]);

            Assert.That(EvacuationPlanner.ForceTargets("n1", nodes, [withLocalDisk], 20), Is.Empty, "disque ou périphérique local : pas de « déplacer quand même »");
        }

        void Evacuation_WhenStoppedGuest_ShouldNeedNoRam()
        {
            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("n2", true, 57 * Gib, 64 * Gib)],
                [new EvacuationCandidate(1, false, 0, 32 * Gib, null, _NoRefusal, [])], 10);
            Assert.That(plan.Single().Target, Is.EqualTo("n2"));
        }

        void Evacuation_WhenSomeTargetsHaveNoStats_ShouldPlaceOnTheKnownOnesOnly()
        {
            var plan = EvacuationPlanner.Plan("n1", [new PlacementNode("blind", true, 0, 0), new PlacementNode("n3", true, 10 * Gib, 64 * Gib)],
                [Guest(1, 4 * Gib), Guest(2, 4 * Gib)], 10);

            Assert.That(plan.Select(d => d.Target), Is.All.EqualTo("n3"), "jamais vers le nœud aux statistiques illisibles, supposé vide");
        }

        void Evacuation_WhenTheReturnTargetHasNoStats_ShouldSayItsRamIsUnknown()
        {
            // Reintegrate: the only target is the origin node.
            var plan = EvacuationPlanner.Plan("", [new PlacementNode("n1", true, 0, 0)], [Guest(1, 4 * Gib)], 10);

            Assert.That(plan.Single().Reasons, Is.EqualTo(new[] { Messages.Placement_TargetsRamUnknown }));
        }

        void CephPg_ShouldFollowPgCalcRoundedToPowerOfTwo(int osds, int size, double share, int expected) =>
            Assert.That(CephPgCalculator.Recommended(osds, size, share), Is.EqualTo(expected));

        void OsType_ShouldRecognizeLinuxNames(string name, bool linux) =>
            Assert.That(OsTypeHeuristics.LinuxHint(name, new Dictionary<string, string>()) is not null, Is.EqualTo(linux));

        void OsType_ShouldRecognizeCloudInitDrive() =>
            Assert.That(OsTypeHeuristics.LinuxHint("app-01", new Dictionary<string, string> { ["ide2"] = "ceph:vm-1-cloudinit,media=cdrom" }), Is.EqualTo("Lecteur cloud-init : très probablement Linux"));
    }

    [Test]
    [SetUICulture("fr-FR")]
    public void TargetRefusals_ShouldNameTheNodesNoVmCanReachAndWhy()
    {
        // n4 (added node): storage missing for each VM; n5: outside the allowed list; n3 in maintenance; n2 allowed for one.
        IReadOnlyList<string> Missing(string node) => [$"Stockage absent du nœud {node} : local-lvm"];
        var a = new EvacuationCandidate(1, false, 0, 2 * Gib, new HashSet<string> { "n2", "n4" },
            new Dictionary<string, IReadOnlyList<string>> { ["n4"] = Missing("n4"), ["n2"] = Missing("n2") }, []);
        var b = new EvacuationCandidate(2, false, 0, 2 * Gib, new HashSet<string> { "n2", "n4" }, new Dictionary<string, IReadOnlyList<string>> { ["n4"] = Missing("n4") }, []);
        var pinned = new EvacuationCandidate(3, true, 1 * Gib, 2 * Gib, null, _NoRefusal, ["hostpci0"]);
        PlacementNode Node(string name, bool online = true) => new(name, online, 0, 64 * Gib);

        var refusals = EvacuationPlanner.TargetRefusals("n1", [Node("n1"), Node("n2"), Node("n3"), Node("n4"), Node("n5"), Node("off", false)], [a, b, pinned],
            new Dictionary<string, string> { ["n3"] = "maintenance en cours" });

        Assert.That(refusals, Is.EquivalentTo(new Dictionary<string, string>
        {
            ["n3"] = "maintenance en cours", ["n4"] = "Stockage absent du nœud n4 : local-lvm", ["n5"] = "aucune VM du nœud n'y est admise (stockage ou groupe HA)"
        }));
    }

    // used: footprint on the host (allocated RAM); the guest only uses half of it.
    private static EvacuationCandidate Guest(int id, long used) => new(id, true, used / 2, used, null, _NoRefusal, []);

    private static StorageSummary Storage(string name, string node, string content = "images,rootdir", bool active = true) =>
        new() { DatacenterId = "dc", Storage = name, Node = node, Content = content, Active = active };

    private static GuestDisk Disk(string key, string storage, bool movable = true) =>
        new() { Key = key, Storage = storage, Volume = $"{storage}:vm-disk", Movable = movable };
}
