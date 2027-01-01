using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class RebalancePlannerTests
{
    private const long Gib = 1L << 30;
    private static readonly Dictionary<string, IReadOnlyList<string>> _NoRefusal = new();

    private static readonly PlacementNode[] _Unbalanced =
    [
        new("n1", true, 80 * Gib, 100 * Gib),
        new("n2", true, 30 * Gib, 100 * Gib),
        new("n3", true, 40 * Gib, 100 * Gib)
    ];

    /// <summary>There is room for it: what is missing is the gain (0.8 point), not the room. No room: still said so.</summary>
    [TestCase(10, "NoGain")]
    [TestCase(80, "NoRoom")]
    public void Plan_WhenTheOnlyMoveGainsLessThanOnePoint_ShouldNotBlameTheRoom(int reserve, string expected)
    {
        PlacementNode[] nodes = [new("n1", true, 800 * Gib, 1000 * Gib), new("n2", true, 300 * Gib, 1000 * Gib), new("n3", true, 400 * Gib, 1000 * Gib)];

        var plan = RebalancePlanner.Plan(nodes, [Vm(1, "n1", 4)], reserve);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Moves, Is.Empty);
            Assert.That(plan.Blockers.Select(b => (b.VmId, b.Kind.ToString())), Is.EqualTo(new[] { (1, expected) }));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_ShouldHonourRefusalsLocalResourcesStoppedVmsAndReserve", Plan_ShouldHonourRefusalsLocalResourcesStoppedVmsAndReserve),
            ("Plan_WhenANodeHasNoStats_ShouldLeaveItOutAndNameIt", Plan_WhenANodeHasNoStats_ShouldLeaveItOutAndNameIt),
            ("NothingToMove_WhenThePlanMovesAndReachesTheGoal_ShouldBeFalse", NothingToMove_WhenThePlanMovesAndReachesTheGoal_ShouldBeFalse),
            ("Plan_WhenOneNodeOverloaded_ShouldMoveVmsToLeastLoadedUntilBalanced", Plan_WhenOneNodeOverloaded_ShouldMoveVmsToLeastLoadedUntilBalanced),
            ("Plan_WhenOnlyOneSmallVmCanMove_ShouldSayTheGoalIsNotReached", Plan_WhenOnlyOneSmallVmCanMove_ShouldSayTheGoalIsNotReached),
            ("Plan_ShouldStopAtMaxMovesAndMoveEachVmOnce", Plan_ShouldStopAtMaxMovesAndMoveEachVmOnce),
            ("Plan_WhenNoNodeHasStats_ShouldProposeNothingAndNameThemAll", Plan_WhenNoNodeHasStats_ShouldProposeNothingAndNameThemAll),
            ("Plan_WhenAlreadyBalanced_ShouldProposeNothing", Plan_WhenAlreadyBalanced_ShouldProposeNothing),
            ("Plan_WhenSingleNode_ShouldProposeNothing", Plan_WhenSingleNode_ShouldProposeNothing),
            ("Plan_WhenNothingCanMove_ShouldNameTheBlockingVmsAndWhy", Plan_WhenNothingCanMove_ShouldNameTheBlockingVmsAndWhy),
            ("Plan_WhenTheVmUsesLessThanAllocated_ShouldRelieveTheSourceByItsRealUseOnly", Plan_WhenTheVmUsesLessThanAllocated_ShouldRelieveTheSourceByItsRealUseOnly));

        void Plan_WhenTheVmUsesLessThanAllocated_ShouldRelieveTheSourceByItsRealUseOnly()
        {
            // A: 64 GiB, 60 used including a VM with 40 GiB allocated that occupies 20 of them; B: 128 GiB, 10 used.
            PlacementNode[] nodes = [new("a", true, 60 * Gib, 64 * Gib), new("b", true, 10 * Gib, 128 * Gib)];
            var vm = new RebalanceCandidate(new EvacuationCandidate(1, true, 20 * Gib, 40 * Gib, null, _NoRefusal, []), "a");

            var plan = RebalancePlanner.Plan(nodes, [vm], 0);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves.Select(m => m.VmId), Is.EqualTo(new[] { 1 }));
                Assert.That(plan.After["a"], Is.EqualTo(40.0 / 64).Within(0.001), "60 − 20 Gio, pas 60 − 40");
                Assert.That(plan.After["b"], Is.EqualTo(50.0 / 128).Within(0.001), "la cible reçoit l'empreinte entière");
            });
        }

        void Plan_ShouldHonourRefusalsLocalResourcesStoppedVmsAndReserve()
        {
            var refused = new RebalanceCandidate(new EvacuationCandidate(1, true, 20 * Gib, 32 * Gib, null,
                new Dictionary<string, IReadOnlyList<string>> { ["n2"] = ["Stockage absent du nœud : zfs-fast"] }, []), "n1");
            var pinned = new RebalanceCandidate(new EvacuationCandidate(2, true, 20 * Gib, 32 * Gib, null, _NoRefusal, ["hostpci0"]), "n1");
            var stopped = new RebalanceCandidate(new EvacuationCandidate(3, false, 0, 32 * Gib, null, _NoRefusal, []), "n1");
            // n2 only has room for 5 GiB before the 10% reserve: a 20 GiB VM does not fit there.
            PlacementNode[] nodes = [new("n1", true, 80 * Gib, 100 * Gib), new("n2", true, 85 * Gib, 100 * Gib), new("n3", true, 20 * Gib, 100 * Gib)];

            var plan = RebalancePlanner.Plan(nodes, [refused, pinned, stopped], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves.Select(m => m.VmId), Has.None.EqualTo(2).And.None.EqualTo(3), "ressource locale, VM arretee");
                Assert.That(plan.Moves.Where(m => m.VmId == 1).Select(m => m.To), Has.None.EqualTo("n2"), "refus Proxmox et reserve");
            });
        }

        // gib: footprint on the host (allocated RAM)
        void Plan_WhenANodeHasNoStats_ShouldLeaveItOutAndNameIt()
        {
            PlacementNode[] nodes = [.. _Unbalanced, new("blind", true, 0, 0)];

            var plan = RebalancePlanner.Plan(nodes, [Vm(1, "n1", 20), Vm(2, "n1", 8), Vm(5, "blind", 4)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.UnknownNodes, Is.EqualTo(new[] { "blind" }));
                Assert.That(plan.Moves.Select(m => m.To), Has.None.EqualTo("blind"), "ni cible…");
                Assert.That(plan.Moves.Select(m => m.VmId), Has.None.EqualTo(5), "… ni source");
                Assert.That(plan.Before.Keys, Has.None.EqualTo("blind"));
                Assert.That(plan.Moves, Is.Not.Empty, "les autres nœuds sont rééquilibrés quand même");
            });
        }

        void NothingToMove_WhenThePlanMovesAndReachesTheGoal_ShouldBeFalse()
        {
            // "Nothing to move" shown above a plan of 3 migrations that reaches its goal.
            var moving = RebalancePlanner.Plan(_Unbalanced, [Vm(1, "n1", 20), Vm(2, "n1", 8), Vm(3, "n1", 4), Vm(4, "n3", 10)], 10);
            PlacementNode[] even = [new("n1", true, 52 * Gib, 100 * Gib), new("n2", true, 50 * Gib, 100 * Gib), new("n3", true, 48 * Gib, 100 * Gib)];

            Assert.Multiple(() =>
            {
                Assert.That(moving.Moves, Is.Not.Empty);
                Assert.That(moving.Reached, Is.True);
                Assert.That(moving.NothingToMove, Is.False);
                Assert.That(RebalancePlanner.Plan(even, [Vm(1, "n1", 4)], 10).NothingToMove, Is.True);
            });
        }

        void Plan_WhenOneNodeOverloaded_ShouldMoveVmsToLeastLoadedUntilBalanced()
        {
            RebalanceCandidate[] guests = [Vm(1, "n1", 20), Vm(2, "n1", 8), Vm(3, "n1", 4), Vm(4, "n3", 10)];

            var plan = RebalancePlanner.Plan(_Unbalanced, guests, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves, Is.Not.Empty);
                Assert.That(plan.Moves[0], Is.EqualTo(new RebalanceMove(1, "n1", "n2", 20 * Gib, 20 * Gib)), "la migration qui reduit le plus l'ecart, vers le moins charge");
                Assert.That(RebalancePlan.Spread(plan.After), Is.LessThan(RebalancePlan.Spread(plan.Before)));
                Assert.That(plan.After.Values.All(r => Math.Abs(r - 0.5) <= RebalancePlanner.Tolerance + 0.05), Is.True);
            });
        }

        void Plan_WhenOnlyOneSmallVmCanMove_ShouldSayTheGoalIsNotReached()
        {
            // Only a small VM can be migrated: the gap drops a little, far from the 5 points (the report: "39,8 % → 34,9 %" without a word).
            var plan = RebalancePlanner.Plan(_Unbalanced, [Vm(1, "n1", 4)], 10);
            var balanced = RebalancePlanner.Plan(_Unbalanced, [Vm(1, "n1", 20), Vm(2, "n1", 8), Vm(3, "n1", 4), Vm(4, "n3", 10)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves, Has.Count.EqualTo(1));
                Assert.That(plan.Reached, Is.False);
                Assert.That(balanced.Reached, Is.True);
            });
        }

        void Plan_WhenNothingCanMove_ShouldNameTheBlockingVmsAndWhy()
        {
            var pinned = new RebalanceCandidate(new EvacuationCandidate(2, true, 20 * Gib, 32 * Gib, null, _NoRefusal, ["hostpci0"]), "n1");
            var big = Vm(1, "n1", 60);

            var plan = RebalancePlanner.Plan(_Unbalanced, [pinned, big], 40);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves, Is.Empty);
                Assert.That(plan.Blockers.Select(b => (b.VmId, b.Kind)), Is.EquivalentTo(new[] { (2, RebalanceBlockKind.LocalResources), (1, RebalanceBlockKind.NoRoom) }));
                Assert.That(RebalancePlanner.Plan(_Unbalanced, [Vm(3, "n1", 4)], 10).Blockers, Is.Empty, "un plan qui migre ne nomme personne");
            });
        }

        void Plan_ShouldStopAtMaxMovesAndMoveEachVmOnce()
        {
            var guests = Enumerable.Range(1, 30).Select(i => Vm(i, "n1", 2)).ToArray();

            var plan = RebalancePlanner.Plan(_Unbalanced, guests, 10, maxMoves: 3);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves, Has.Count.EqualTo(3));
                Assert.That(plan.Moves.Select(m => m.VmId).Distinct().Count(), Is.EqualTo(3));
            });
        }

        void Plan_WhenNoNodeHasStats_ShouldProposeNothingAndNameThemAll()
        {
            var plan = RebalancePlanner.Plan([new PlacementNode("a", true, 0, 0), new PlacementNode("b", true, 0, 0)], [Vm(1, "a", 4)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Moves, Is.Empty);
                Assert.That(plan.UnknownNodes, Is.EqualTo(new[] { "a", "b" }));
            });
        }

        void Plan_WhenAlreadyBalanced_ShouldProposeNothing()
        {
            PlacementNode[] nodes = [new("n1", true, 52 * Gib, 100 * Gib), new("n2", true, 50 * Gib, 100 * Gib), new("n3", true, 48 * Gib, 100 * Gib)];

            Assert.That(RebalancePlanner.Plan(nodes, [Vm(1, "n1", 4)], 10).Moves, Is.Empty);
        }

        void Plan_WhenSingleNode_ShouldProposeNothing() =>
            Assert.That(RebalancePlanner.Plan([new PlacementNode("n1", true, 90 * Gib, 100 * Gib)], [Vm(1, "n1", 10)], 10).Moves, Is.Empty);
    }

    private static RebalanceCandidate Vm(int id, string node, long gib) =>
        new(new EvacuationCandidate(id, true, gib * Gib, gib * Gib, null, _NoRefusal, []), node);
}
