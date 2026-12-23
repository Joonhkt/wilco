using Entities.Resources;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class PlacementCalculatorTests
{
    private const long Gib = 1L << 30;
    private static readonly PlacementConstraints _NoConstraints = new(null, new Dictionary<string, IReadOnlyList<string>>());

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_WhenProxmoxRefusesNode_ShouldNotAllowIt", Plan_WhenProxmoxRefusesNode_ShouldNotAllowIt),
            ("Plan_ShouldExcludeSourceAndRecommendMostFreeNode", Plan_ShouldExcludeSourceAndRecommendMostFreeNode),
            ("Plan_WhenATargetHasNoStats_ShouldSayItsRamIsUnknownAndNeverRecommendIt", Plan_WhenATargetHasNoStats_ShouldSayItsRamIsUnknownAndNeverRecommendIt),
            ("Plan_WhenRamUsedAboveReserve_ShouldNotFit", Plan_WhenRamUsedAboveReserve_ShouldNotFit),
            ("Plan_WhenAnOfflineNodeHasNoStats_ShouldOnlySayItIsOffline", Plan_WhenAnOfflineNodeHasNoStats_ShouldOnlySayItIsOffline),
            ("Plan_WhenGuestStopped_ShouldNeedNoRam", Plan_WhenGuestStopped_ShouldNeedNoRam),
            ("Plan_WhenGuestIsATemplate_ShouldMigrateOfflineWithoutRamReserve", Plan_WhenGuestIsATemplate_ShouldMigrateOfflineWithoutRamReserve),
            ("Plan_ShouldCountTheHostFootprintNotTheUsedRam", Plan_ShouldCountTheHostFootprintNotTheUsedRam),
            ("Plan_WhenNodeOffline_ShouldNotAllowIt", Plan_WhenNodeOffline_ShouldNotAllowIt),
            ("Plan_WhenARunningContainerReadsZeroRam_ShouldStillKeepTheReserve", Plan_WhenARunningContainerReadsZeroRam_ShouldStillKeepTheReserve));

        void Plan_WhenARunningContainerReadsZeroRam_ShouldStillKeepTheReserve()
        {
            // CT barely started (0 B read), pve-demo1 at 80.7% "possible", then "Not enough RAM" at 19 MB.
            var node = new PlacementNode("n2", true, (long)(0.807 * 64 * Gib), 64 * Gib);
            var zero = PlacementCalculator.Plan("n1", 0, 1 * Gib, true, [node], _NoConstraints, 20, container: true).Single();
            var some = PlacementCalculator.Plan("n1", 19L << 20, 1 * Gib, true, [node], _NoConstraints, 20, container: true).Single();
            Assert.Multiple(() =>
            {
                Assert.That(zero.Fits, Is.False, "la réserve de 20 % compte même à 0 o");
                Assert.That(zero.Fits, Is.EqualTo(some.Fits), "même verdict d'une lecture à l'autre");
            });
        }

        void Plan_WhenProxmoxRefusesNode_ShouldNotAllowIt()
        {
            var constraints = new PlacementConstraints(new HashSet<string> { "n3" },
                new Dictionary<string, IReadOnlyList<string>> { ["n2"] = ["Stockage absent du nœud : zfs-fast"] });

            var plan = PlacementCalculator.Plan("n1", 1 * Gib, 2 * Gib, true,
                [new PlacementNode("n2", true, 1 * Gib, 64 * Gib), new PlacementNode("n3", true, 30 * Gib, 64 * Gib)], constraints, 10);

            var n2 = plan.Single(c => c.Node == "n2");
            Assert.Multiple(() =>
            {
                Assert.That(n2.Allowed, Is.False);
                Assert.That(n2.Reasons, Does.Contain("Stockage absent du nœud : zfs-fast"));
                Assert.That(plan.Single(c => c.Recommended).Node, Is.EqualTo("n3"));
            });
        }

        void Plan_ShouldExcludeSourceAndRecommendMostFreeNode()
        {
            var plan = PlacementCalculator.Plan("n1", 8 * Gib, 16 * Gib, true,
                [new PlacementNode("n1", true, 10 * Gib, 64 * Gib), new PlacementNode("n2", true, 40 * Gib, 64 * Gib), new PlacementNode("n3", true, 20 * Gib, 64 * Gib)],
                _NoConstraints, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Select(c => c.Node), Is.EquivalentTo(new[] { "n2", "n3" }));
                Assert.That(plan[0].Node, Is.EqualTo("n3"));
                Assert.That(plan[0].Recommended, Is.True);
                Assert.That(plan.Count(c => c.Recommended), Is.EqualTo(1));
            });
        }

        void Plan_WhenATargetHasNoStats_ShouldSayItsRamIsUnknownAndNeverRecommendIt()
        {
            var plan = PlacementCalculator.Plan("n1", 1 * Gib, 2 * Gib, true,
                [new PlacementNode("blind", true, 0, 0), new PlacementNode("n3", true, 30 * Gib, 64 * Gib)], _NoConstraints, 10);

            var blind = plan.Single(c => c.Node == "blind");
            Assert.Multiple(() =>
            {
                Assert.That(blind is { Fits: false, Recommended: false, MemUnknown: true }, Is.True, "ni pleine ni vide : inconnue");
                Assert.That(blind.Reasons, Is.EqualTo(new[] { Messages.Placement_NodeRamUnknown }), "pas « RAM insuffisante »");
                Assert.That(plan.Single(c => c.Recommended).Node, Is.EqualTo("n3"));
                Assert.That(plan.Single(c => c.Node == "n3").MemUnknown, Is.False);
            });
        }

        void Plan_WhenRamUsedAboveReserve_ShouldNotFit()
        {
            // 64 GiB, 10% reserve → 57.6 GiB usable; 52 + 8 = 60: does not fit.
            var plan = PlacementCalculator.Plan("n1", 8 * Gib, 16 * Gib, true, [new PlacementNode("n2", true, 52 * Gib, 64 * Gib)], _NoConstraints, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan[0].Fits, Is.False);
                Assert.That(plan[0].Recommended, Is.False);
                Assert.That(plan[0].Reasons, Is.Not.Empty);
            });
        }

        void Plan_WhenAnOfflineNodeHasNoStats_ShouldOnlySayItIsOffline()
        {
            var plan = PlacementCalculator.Plan("n1", 1 * Gib, 2 * Gib, true, [new PlacementNode("n2", false, 0, 0)], _NoConstraints, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan[0].MemUnknown, Is.False);
                Assert.That(plan[0].Reasons, Is.EqualTo(new[] { Messages.Placement_NodeOffline }));
            });
        }

        void Plan_WhenGuestIsATemplate_ShouldMigrateOfflineWithoutRamReserve()
        {
            // A template is "stopped" for Proxmox: never "running", so no RAM to plan on the target, even nearly full.
            var template = new global::Entities.Models.GuestSummary { DatacenterId = "dc", DatacenterName = "dc", VmId = 9000, Name = "tpl", Status = "stopped", IsTemplate = true, MemTotal = 32 * Gib };
            var plan = PlacementCalculator.Plan("n1", template.MemUsed, template.MemTotal, template.IsRunning, [new PlacementNode("n2", true, 63 * Gib, 64 * Gib)], _NoConstraints, 10);

            Assert.Multiple(() =>
            {
                Assert.That(template.IsRunning, Is.False);
                Assert.That(plan[0].Fits, Is.True, "aucune RAM à l'arrivée d'un modèle");
                Assert.That(plan[0].Reasons, Is.Empty);
            });
        }

        void Plan_WhenGuestStopped_ShouldNeedNoRam()
        {
            var plan = PlacementCalculator.Plan("n1", 0, 32 * Gib, false, [new PlacementNode("n2", true, 60 * Gib, 64 * Gib)], _NoConstraints, 10);

            Assert.That(plan[0].Fits, Is.True, "60/64 depasse la reserve de 10 %, mais une VM arretee n'y met aucune RAM");

            Assert.That(plan[0].Reasons, Is.Empty);
        }

        void Plan_ShouldCountTheHostFootprintNotTheUsedRam()
        {
            // A VM with 32 GiB allocated that only uses 4 (as seen by the guest) occupies 32 GiB on the host: it does not fit on a node at 50 / 64.
            var plan = PlacementCalculator.Plan("n1", 4 * Gib, 32 * Gib, true, [new PlacementNode("n2", true, 50 * Gib, 64 * Gib)], _NoConstraints, 10);

            Assert.That(plan[0].Fits, Is.False);
        }

        void Plan_WhenNodeOffline_ShouldNotAllowIt()
        {
            var plan = PlacementCalculator.Plan("n1", 1 * Gib, 2 * Gib, true, [new PlacementNode("n2", false, 0, 64 * Gib)], _NoConstraints, 10);
            Assert.That(plan[0].Allowed, Is.False);
        }
    }
}
