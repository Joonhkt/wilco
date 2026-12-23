using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>N+1: used (or configured) RAM, VM by VM placement, non-relocatable VMs counted separately, HA or manual restart, quorum.</summary>
[TestFixture]
public sealed class CapacityCalculatorTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_WhenRealCase_ShouldBeAbsorbedInUsedRamButNotInConfiguredRam", Compute_WhenRealCase_ShouldBeAbsorbedInUsedRamButNotInConfiguredRam),
            ("Compute_WhenGuestHasLocalDisk_ShouldCountItApartAndNeverBeGreen", Compute_WhenGuestHasLocalDisk_ShouldCountItApartAndNeverBeGreen),
            ("Compute_WhenUsedBasis_ShouldCountUsedRamAndKeepTheHostFootprintAsInformation", Compute_WhenUsedBasis_ShouldCountUsedRamAndKeepTheHostFootprintAsInformation),
            ("Compute_WhenABigGuestFitsNowhere_ShouldNotBeAbsorbedEvenIfTheSumFits", Compute_WhenABigGuestFitsNowhere_ShouldNotBeAbsorbedEvenIfTheSumFits),
            ("Compute_ShouldSplitHaRestartsFromManualRestarts", Compute_ShouldSplitHaRestartsFromManualRestarts),
            ("Compute_WhenBasisIsConfigured_ShouldCountConfiguredRam", Compute_WhenBasisIsConfigured_ShouldCountConfiguredRam),
            ("Compute_WhenAReceiverIsOffline_ShouldOnlyCountOnlineNodes", Compute_WhenAReceiverIsOffline_ShouldOnlyCountOnlineNodes),
            ("Compute_WhenReplicatedLocalDisk_ShouldOnlyPlaceItOnTheReplicationTarget", Compute_WhenReplicatedLocalDisk_ShouldOnlyPlaceItOnTheReplicationTarget),
            ("Compute_ShouldCountRestartMemoryInTheBasisOfTheCalculation (CapacityBasis.Used, 1, 2)", () => Compute_ShouldCountRestartMemoryInTheBasisOfTheCalculation(CapacityBasis.Used, 1, 2)),
            ("Compute_ShouldCountRestartMemoryInTheBasisOfTheCalculation (CapacityBasis.Configured, 4, 3)", () => Compute_ShouldCountRestartMemoryInTheBasisOfTheCalculation(CapacityBasis.Configured, 4, 3)),
            ("Compute_WhenTwoNodesWithoutQDevice_ShouldLoseQuorumEvenWithPlentyOfRam", Compute_WhenTwoNodesWithoutQDevice_ShouldLoseQuorumEvenWithPlentyOfRam),
            ("Compute_WhenNodeIsLost_ShouldGiveEachRelocatableGuestItsTarget", Compute_WhenNodeIsLost_ShouldGiveEachRelocatableGuestItsTarget),
            ("Compute_WhenOvercommitThresholdsAreSet_ShouldReportAboveTheWarningOnly", Compute_WhenOvercommitThresholdsAreSet_ShouldReportAboveTheWarningOnly),
            ("Compute_WhenEverythingRestartsElsewhere_ShouldBeAbsorbed", Compute_WhenEverythingRestartsElsewhere_ShouldBeAbsorbed),
            ("Compute_WhenNoNodeHasRoom_ShouldKeepTheGuestWithoutTarget", Compute_WhenNoNodeHasRoom_ShouldKeepTheGuestWithoutTarget),
            ("Compute_ByDefault_ShouldCountTheHostFootprintOfTheVms", Compute_ByDefault_ShouldCountTheHostFootprintOfTheVms),
            ("Compute_WhenUsedRamIsUnknown_ShouldCountConfiguredRamAndSayIt", Compute_WhenUsedRamIsUnknown_ShouldCountConfiguredRamAndSayIt),
            ("Compute_WhenQuorumCannotBeVerified_ShouldNotBeGreen", Compute_WhenQuorumCannotBeVerified_ShouldNotBeGreen),
            ("Compute_WhenANodeHasNoStats_ShouldSayItsRamIsUnknownAndCountNoRoomOnIt", Compute_WhenANodeHasNoStats_ShouldSayItsRamIsUnknownAndCountNoRoomOnIt),
            ("Worst_ShouldIgnoreOfflineNodes", Worst_ShouldIgnoreOfflineNodes),
            ("Compute_WhenNodeHasNothingToMove_ShouldSaySo", Compute_WhenNodeHasNothingToMove_ShouldSaySo),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { 190L << 30, 190L << 30 }, "190 + 190 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { 190L << 30, 190L << 30 }, "190 + 190 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { 332L << 30 }, "332 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { 332L << 30 }, "332 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { (5L << 30) / 2 }, "2,5 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { (5L << 30) / 2 }, "2,5 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { 512L << 20, 3L << 30 }, "0,5 + 3 Go")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { 512L << 20, 3L << 30 }, "0,5 + 3 Go")),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { 0 }, "0 o")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { 0 }, "0 o")),
            ("""Amounts_ShouldShareTheUnitOfTheLargestValue (new long[] { 3L << 40 }, "3 To")""", () => Amounts_ShouldShareTheUnitOfTheLargestValue(new long[] { 3L << 40 }, "3 To")),
            ("""ParseBasis_ShouldDefaultToTheHostFootprint ("utilisee", CapacityBasis.Used)""", () => ParseBasis_ShouldDefaultToTheHostFootprint("utilisee", CapacityBasis.Used)),
            ("""ParseBasis_ShouldDefaultToTheHostFootprint ("configuree", CapacityBasis.Configured)""", () => ParseBasis_ShouldDefaultToTheHostFootprint("configuree", CapacityBasis.Configured)),
            ("""ParseBasis_ShouldDefaultToTheHostFootprint ("CONFIGUREE", CapacityBasis.Configured)""", () => ParseBasis_ShouldDefaultToTheHostFootprint("CONFIGUREE", CapacityBasis.Configured)),
            ("""ParseBasis_ShouldDefaultToTheHostFootprint ("", CapacityBasis.Configured)""", () => ParseBasis_ShouldDefaultToTheHostFootprint("", CapacityBasis.Configured)),
            ("ParseBasis_ShouldDefaultToTheHostFootprint (null, CapacityBasis.Configured)", () => ParseBasis_ShouldDefaultToTheHostFootprint(null, CapacityBasis.Configured)),
            ("""HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart ("started", true)""", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart("started", true)),
            ("""HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart ("migrate", true)""", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart("migrate", true)),
            ("""HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart ("ignored", false)""", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart("ignored", false)),
            ("""HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart ("stopped", false)""", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart("stopped", false)),
            ("""HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart ("error", false)""", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart("error", false)),
            ("HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart (null, false)", () => HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart(null, false)));

        // <summary>
        // 500 GB per node, pve1 and pve2 at 260 GB used (240 GB free, 190 GB up to 90%), pve3 carries 332 GB
        // used by its VMs (420 GB configured).
        // </summary>
        void Compute_WhenRealCase_ShouldBeAbsorbedInUsedRamButNotInConfiguredRam()
        {
            var cluster = new[] { Node("pve1", 260 * Gib, 500 * Gib), Node("pve2", 260 * Gib, 500 * Gib), Node("pve3", 340 * Gib, 500 * Gib) };
            var guests = Enumerable.Range(0, 4).Select(i => Vm(300 + i, "pve3", used: 83 * Gib, max: 105 * Gib, name: $"cobalt-{i}")).ToList();

            var (used, survivesUsed, _) = CapacityCalculator.Compute(cluster, guests, 10, Context(Quorum(3)), CapacityBasis.Used);
            var (configured, survivesConfigured, findings) = CapacityCalculator.Compute(cluster, guests, 10, Context(Quorum(3)), CapacityBasis.Configured);

            var pve3 = used.Single(n => n.Node == "pve3");
            var pve3Configured = configured.Single(n => n.Node == "pve3");
            Assert.Multiple(() =>
            {
                Assert.That(survivesUsed, Is.True, "en RAM utilisée, la perte de pve3 est absorbée");
                Assert.That(pve3.LossVerdict, Is.EqualTo(NodeLossVerdict.Absorbed));
                Assert.That(pve3.LossSummary, Does.Contain("190 + 190 Go (pve1, pve2)").And.Contain("absorbé"));
                Assert.That(pve3.Receivers.Select(r => r.Node), Is.EqualTo(new[] { "pve1", "pve2" }));
                Assert.That(pve3.BasisNote, Does.StartWith("En empreinte sur l'hôte (420 Go), la perte de pve3 ne tiendrait pas"));

                Assert.That(survivesConfigured, Is.False, "en RAM configurée, elle ne l'est pas");
                Assert.That(pve3Configured.LossVerdict, Is.EqualTo(NodeLossVerdict.NotAbsorbed));
                Assert.That(pve3Configured.Unplaced, Has.Count.EqualTo(2), "une VM de 105 Go par nœud receveur, pas deux");
                Assert.That(pve3Configured.LossSummary, Does.StartWith("pve3 : 420 Go d'empreinte de ses VM sur l'hôte ; libres jusqu'à 90 % sur les autres : 190 + 190 Go")
                    .And.Contains("non absorbé, pas de place pour cobalt-"));
                Assert.That(findings, Has.Some.EqualTo(pve3Configured.LossSummary));
            });
        }

        void Compute_WhenGuestHasLocalDisk_ShouldCountItApartAndNeverBeGreen()
        {
            var locality = new Dictionary<int, GuestLocality>
            {
                [100] = new() { LocalStorages = ["zfs-fast"] }
            };

            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)],
                [Vm(100, "n1", max: 8 * Gib, name: "dev-sql-01"), Vm(101, "n1", max: 4 * Gib)], 10, Context(Quorum(3), locality));

            var n1 = nodes.Single(n => n.Node == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False);
                Assert.That(n1.LossVerdict, Is.EqualTo(NodeLossVerdict.Partial));
                Assert.That(n1.NotRelocatable.Single().VmId, Is.EqualTo(100));
                Assert.That(n1.NotRelocatable.Single().Reason, Does.Contain("zfs-fast"));
                Assert.That(n1.LossToAbsorb, Is.EqualTo(4 * Gib), "seule la VM relogeable est à reloger");
                Assert.That(findings, Has.Some.Contains("dev-sql-01 (disque local sur zfs-fast)"));
            });
        }

        void Compute_WhenUsedBasis_ShouldCountUsedRamAndKeepTheHostFootprintAsInformation()
        {
            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 20 * Gib), Node("n2", 47 * Gib)], [Vm(1, "n1", used: 2 * Gib, max: 16 * Gib)],
                10, Context(), CapacityBasis.Used);

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.True);
                Assert.That(nodes[0].RamFits, Is.True);
                Assert.That(nodes[0].RamFitsUsed, Is.True);
                Assert.That(nodes[0].RamFitsConfigured, Is.False);
                Assert.That(nodes[0].LossUsedMem, Is.EqualTo(2 * Gib));
                Assert.That(nodes[0].LossVerdict, Is.EqualTo(NodeLossVerdict.Absorbed));
                Assert.That(nodes[0].BasisNote, Does.Contain("16 Go"));
                Assert.That(findings, Has.Some.EqualTo(nodes[0].BasisNote), "repris dans les remarques du rapport");
            });
        }

        void Compute_WhenABigGuestFitsNowhere_ShouldNotBeAbsorbedEvenIfTheSumFits()
        {
            // 37.6 GB free on n1 and on n2 (75 GB in total): the sum fits, but a VM cannot be cut in two.
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 20 * Gib), Node("n2", 20 * Gib), Node("n3", 55 * Gib)],
                [Vm(1, "n3", used: 50 * Gib, max: 60 * Gib, name: "gros-sql")], 10, Context(Quorum(3)), CapacityBasis.Used);

            var n3 = nodes.Single(n => n.Node == "n3");
            Assert.Multiple(() =>
            {
                Assert.That(n3.Receivers.Sum(r => r.Free), Is.GreaterThan(50 * Gib));
                Assert.That(n3.RamFits, Is.False);
                Assert.That(n3.LossVerdict, Is.EqualTo(NodeLossVerdict.NotAbsorbed));
                Assert.That(n3.Unplaced.Single().Name, Is.EqualTo("gros-sql"));
                Assert.That(n3.LossSummary, Does.EndWith("→ non absorbé, pas de place pour gros-sql (50 Go)"));
            });
        }

        void Compute_ShouldSplitHaRestartsFromManualRestarts()
        {
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)],
            [
                Vm(1, "n1", max: 4 * Gib, ha: "started"), Vm(2, "n1", max: 2 * Gib, ha: "ignored"), Vm(3, "n1", max: 1 * Gib), Vm(4, "n1", max: 8 * Gib, running: false)
            ], 10, Context(Quorum(3)));

            var n1 = nodes.Single(n => n.Node == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(n1.HaRestart, Is.EqualTo(1));
                Assert.That(n1.HaRestartMem, Is.EqualTo(4 * Gib));
                Assert.That(n1.ManualRestart, Is.EqualTo(2), "HA « ignored » : à relancer à la main ; VM arrêtée : rien à relancer");
                Assert.That(n1.ManualRestartMem, Is.EqualTo(3 * Gib));
            });
        }

        void Compute_WhenBasisIsConfigured_ShouldCountConfiguredRam()
        {
            // The VM only uses 2 GiB, but cold-restarted it can take back its 16 GiB: 10 GiB free is not enough.
            var (nodes, survives, _) = CapacityCalculator.Compute([Node("n1", 20 * Gib), Node("n2", 47 * Gib)], [Vm(1, "n1", used: 2 * Gib, max: 16 * Gib)], 10,
                Context(), CapacityBasis.Configured);

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False);
                Assert.That(nodes[0].RamFits, Is.False);
                Assert.That(nodes[0].LossVerdict, Is.EqualTo(NodeLossVerdict.NotAbsorbed));
                Assert.That(nodes[0].LossToAbsorb, Is.EqualTo(16 * Gib));
                Assert.That(nodes[0].BasisNote, Does.StartWith("En RAM utilisée (2 Go), la perte de n1 tiendrait"), "l'autre base en information");
            });
        }

        void Compute_WhenAReceiverIsOffline_ShouldOnlyCountOnlineNodes()
        {
            var offline = Node("n2", 0) with { Status = "offline" };

            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 50 * Gib), offline, Node("n3", 20 * Gib)],
                [Vm(1, "n3", used: 10 * Gib, max: 12 * Gib)], 10, Context(Quorum(3)));

            var n3 = nodes.Single(n => n.Node == "n3");
            Assert.Multiple(() =>
            {
                Assert.That(n3.Receivers.Select(r => r.Node), Is.EqualTo(new[] { "n1" }), "un nœud hors ligne ne reçoit rien");
                Assert.That(n3.RamFits, Is.False, "7,6 Go libres sur n1 seulement");
                Assert.That(n3.LossSummary, Does.Contain("(n1)").And.Not.Contains("n2"));
                Assert.That(nodes.Single(n => n.Node == "n2").LossSummary, Is.Empty, "nœud déjà perdu");
            });
        }

        void Compute_WhenReplicatedLocalDisk_ShouldOnlyPlaceItOnTheReplicationTarget()
        {
            // n3 has the room, but the replicated copy is on n2, which does not.
            var locality = new Dictionary<int, GuestLocality> { [100] = new() { LocalStorages = ["zfs-fast"], ReplicatedTo = ["n2"] } };

            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 55 * Gib), Node("n3", 2 * Gib)], [Vm(100, "n1", max: 8 * Gib)], 10,
                Context(Quorum(3), locality));

            var n1 = nodes.Single(n => n.Node == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(n1.NotRelocatable, Is.Empty);
                Assert.That(n1.RamFits, Is.False);
                Assert.That(n1.LossVerdict, Is.EqualTo(NodeLossVerdict.NotAbsorbed));
            });
        }

        void Compute_ShouldCountRestartMemoryInTheBasisOfTheCalculation(CapacityBasis basis, int haGib, int manualGib)
        {
            // Used RAM unknown (0) for VM 3: its configured RAM counts, as in the calculation.
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)],
            [
                Vm(1, "n1", used: 1 * Gib, max: 4 * Gib, ha: "started"), Vm(2, "n1", used: 1 * Gib, max: 2 * Gib), Vm(3, "n1", max: 1 * Gib)
            ], 10, Context(Quorum(3)), basis);

            var n1 = nodes.Single(n => n.Node == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(n1.HaRestartMem, Is.EqualTo(haGib * Gib));
                Assert.That(n1.ManualRestartMem, Is.EqualTo(manualGib * Gib));
            });
        }

        void Compute_WhenTwoNodesWithoutQDevice_ShouldLoseQuorumEvenWithPlentyOfRam()
        {
            var quorum = QuorumRules.Describe(2, 2, QDeviceState.Absent, null, null);

            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib)], [Vm(1, "n1", max: 1 * Gib, ha: "started")], 10,
                Context(quorum));

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False, "jamais « vert »");
                Assert.That(nodes.All(n => n.LossVerdict == NodeLossVerdict.QuorumLost), Is.True);
                Assert.That(nodes.All(n => n.RamFits), Is.True, "la place n'est pas en cause");
                Assert.That(findings, Has.Some.Contains("QDevice").And.Some.Contains("quorum"));
            });
        }

        void Compute_WhenNodeIsLost_ShouldGiveEachRelocatableGuestItsTarget()
        {
            // n1 goes down: the biggest VM goes to the node with the most room (n3), the next one to n2; HA restarts the first only.
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 30 * Gib), Node("n2", 20 * Gib), Node("n3", 10 * Gib)],
                [Vm(1, "n1", used: 20 * Gib, max: 24 * Gib, ha: "started", name: "gros"), Vm(2, "n1", used: 8 * Gib, max: 8 * Gib, name: "petit")], 10, Context(Quorum(3)), CapacityBasis.Used);

            var placements = nodes[0].Placements;
            Assert.Multiple(() =>
            {
                Assert.That(placements.Select(p => (p.VmId, p.Name, p.Target, p.Ha)),
                    Is.EqualTo(new[] { (1, "gros", (string?)"n3", true), (2, "petit", (string?)"n2", false) }));
                Assert.That(placements.Select(p => p.Mem), Is.EqualTo(new[] { 20 * Gib, 8 * Gib }), "RAM utilisée, base du calcul par défaut");
            });
        }

        void Compute_WhenOvercommitThresholdsAreSet_ShouldReportAboveTheWarningOnly()
        {
            // 16 cores, 4 VMs with 2 vCPUs running: 0.5 ×; warning threshold lowered to 0.25 ×.
            var guests = Enumerable.Range(1, 4).Select(i => Vm(i, "n1", used: Gib, max: Gib)).ToList();

            var (_, _, byDefault) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib)], guests, 10, Context(Quorum(2)));
            var (_, _, lowered) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib)], guests, 10, Context(Quorum(2)), CapacityBasis.Used,
                new OvercommitThresholds(0.25, 1, 1, 1.5));

            Assert.Multiple(() =>
            {
                Assert.That(byDefault, Has.None.Contains("vCPU en marche par cœur"));
                Assert.That(lowered, Has.Some.Match(@"^n1 : 0[,.]5 vCPU en marche par cœur physique\.$"));
            });
        }

        void Compute_WhenEverythingRestartsElsewhere_ShouldBeAbsorbed()
        {
            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib), Node("n3", 10 * Gib)],
                [Vm(1, "n1", max: 8 * Gib, ha: "started"), Vm(2, "n2", max: 8 * Gib), Vm(3, "n3", max: 8 * Gib)], 10, Context(Quorum(3)));

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.True);
                Assert.That(nodes.All(n => n.LossVerdict == NodeLossVerdict.Absorbed && n.LossAbsorbable), Is.True);
                Assert.That(CapacityCalculator.Worst(nodes), Is.EqualTo(NodeLossVerdict.Absorbed));
                Assert.That(findings, Is.Empty);
            });
        }

        void Compute_WhenNoNodeHasRoom_ShouldKeepTheGuestWithoutTarget()
        {
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib, 64 * Gib), Node("n2", 50 * Gib, 64 * Gib)],
                [Vm(1, "n1", used: 0, max: 16 * Gib)], 10, Context(), CapacityBasis.Configured);

            Assert.Multiple(() =>
            {
                Assert.That(nodes[0].Placements, Has.Count.EqualTo(1));
                Assert.That(nodes[0].Placements[0].Target, Is.Null);
                Assert.That(nodes[0].Placements[0].Mem, Is.EqualTo(16 * Gib), "RAM configurée");
                Assert.That(nodes[1].Placements, Is.Empty);
            });
        }

        void Compute_ByDefault_ShouldCountTheHostFootprintOfTheVms()
        {
            // 2 GB used as seen by the guest, 16 GB allocated: n2 must absorb the 16 GB that the QEMU process occupies.
            var (nodes, survives, _) = CapacityCalculator.Compute([Node("n1", 20 * Gib), Node("n2", 47 * Gib)], [Vm(1, "n1", used: 2 * Gib, max: 16 * Gib)],
                10, Context());

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False);
                Assert.That(nodes[0].LossToAbsorb, Is.EqualTo(16 * Gib));
                Assert.That(nodes[0].LossVerdict, Is.EqualTo(NodeLossVerdict.NotAbsorbed));
            });
        }

        void Compute_WhenUsedRamIsUnknown_ShouldCountConfiguredRamAndSayIt()
        {
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib)],
                [Vm(1, "n1", used: 0, max: 16 * Gib), Vm(2, "n1", used: 4 * Gib, max: 8 * Gib)], 10, Context(), CapacityBasis.Used);

            var n1 = nodes.Single(n => n.Node == "n1");
            Assert.Multiple(() =>
            {
                Assert.That(n1.UnknownUsedGuests, Is.EqualTo(1));
                Assert.That(n1.LossUsedMem, Is.EqualTo(20 * Gib), "16 Go configurés (inconnue) + 4 Go utilisés");
                Assert.That(n1.LossSummary, Does.StartWith("n1 : 20 Go utilisés par ses VM").And.EndWith("(VM sans RAM utilisée connue, comptées à leur RAM configurée : 1)"));
            });
        }

        void Compute_WhenQuorumCannotBeVerified_ShouldNotBeGreen()
        {
            var quorum = QuorumRules.Describe(2, 2, QDeviceState.Unknown, null, "Permission check failed");

            var (nodes, survives, findings) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib)], [Vm(1, "n1", max: 1 * Gib)], 10, Context(quorum));

            Assert.Multiple(() =>
            {
                Assert.That(survives, Is.False);
                Assert.That(nodes.All(n => n.LossVerdict == NodeLossVerdict.Absorbed), Is.True, "la place suffit");
                Assert.That(findings, Has.Some.Contains("Permission check failed"));
            });
        }

        void Compute_WhenANodeHasNoStats_ShouldSayItsRamIsUnknownAndCountNoRoomOnIt()
        {
            var blind = Node("blind", 0, 0) with { StatsUnavailable = true, CpuCores = 0 };

            var (nodes, _, findings) = CapacityCalculator.Compute([Node("n1", 10 * Gib), blind], [Vm(1, "n1", used: 4 * Gib, max: 8 * Gib)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(findings, Has.Some.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Capacity_NodeStatsUnknown, ObjectList.Block("blind"))));
                Assert.That(nodes.Single(n => n.Node == "n1").Placements.Single().Target, Is.Null, "aucune place supposée sur le nœud inconnu");
            });
        }

        void Worst_ShouldIgnoreOfflineNodes()
        {
            NodeCapacityDto Dto(string name, bool online, NodeLossVerdict verdict) => new() { Node = name, Online = online, LossVerdict = verdict };

            Assert.That(CapacityCalculator.Worst([Dto("n1", true, NodeLossVerdict.Partial), Dto("n2", false, NodeLossVerdict.QuorumLost)]),
                Is.EqualTo(NodeLossVerdict.Partial));
        }

        void Compute_WhenNodeHasNothingToMove_ShouldSaySo()
        {
            var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 10 * Gib), Node("n2", 10 * Gib)], [Vm(1, "n1", max: 8 * Gib, running: false)], 10, Context());

            Assert.That(nodes[0].LossSummary, Does.Contain("aucune VM en marche"));
        }

        void Amounts_ShouldShareTheUnitOfTheLargestValue(long[] values, string expected) =>
            Assert.That(CapacityCalculator.Amounts(values), Is.EqualTo(expected));

        void ParseBasis_ShouldDefaultToTheHostFootprint(string? value, CapacityBasis expected) =>
            Assert.That(CapacityCalculator.ParseBasis(value), Is.EqualTo(expected));

        void HaRestarts_ShouldOnlyCountGuestsTheHaWouldRestart(string? haState, bool expected) =>
            Assert.That(CapacityCalculator.HaRestarts(Vm(1, "n1", max: Gib, ha: haState)), Is.EqualTo(expected));
    }

    private static CapacityContext Context(QuorumDto? quorum = null, Dictionary<int, GuestLocality>? locality = null) =>
        new(locality ?? new Dictionary<int, GuestLocality>(), quorum);

    private static QuorumDto Quorum(int nodes) => QuorumRules.Describe(nodes, nodes, QDeviceState.Absent, null, null);

    private static NodeSummary Node(string name, long used, long total = 64 * Gib) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", Name = name, Status = "online", CpuCores = 16, MemUsed = used, MemTotal = total
    };

    private static GuestSummary Vm(int id, string node, long used = 0, long max = 0, string? ha = null, string? name = null, bool running = true) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", VmId = id, Name = name ?? $"vm-{id}", Node = node, Status = running ? "running" : "stopped", CpuCores = 2,
        MemUsed = used, MemTotal = max, HaState = ha
    };
}
