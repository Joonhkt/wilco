using Entities.Resources;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Plan of a bulk migration: RAM after all the leaving VMs have arrived, refusal naming the VM, advised target.</summary>
[TestFixture]
public sealed class BulkMigrationPlannerTests
{
    private const long Gb = 1L << 30;
    private static readonly PlacementConstraints _Free = new(null, new Dictionary<string, IReadOnlyList<string>>());

    /// <summary>A VM whose footprint on the host is <paramref name="memHost" /> (its allocated RAM); the guest only uses half of it.</summary>
    private static BulkMigrationGuest Guest(string name, string node, long memHost, bool running = true, PlacementConstraints? constraints = null,
        IReadOnlyList<string>? localResources = null) =>
        new(name, node, running, memHost / 2, memHost, false, constraints ?? _Free, localResources ?? [], []);

    private static readonly PlacementNode[] _Nodes =
    [
        new("pve-1", true, 40 * Gb, 100 * Gb),
        new("pve-2", true, 20 * Gb, 100 * Gb),
        new("pve-3", true, 70 * Gb, 100 * Gb)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Combine_WhenSeveralVmsMove_ShouldAddTheirRamOnTheTarget", Combine_WhenSeveralVmsMove_ShouldAddTheirRamOnTheTarget),
            ("Combine_WhenProxmoxRefusesOneVm_ShouldRefuseTheNodeAndNameTheVm", Combine_WhenProxmoxRefusesOneVm_ShouldRefuseTheNodeAndNameTheVm),
            ("Combine_WhenAVmHasLocalResources_ShouldLeaveItOut", Combine_WhenAVmHasLocalResources_ShouldLeaveItOut),
            ("Combine_WhenTheTargetIsSourceOfSomeVms_ShouldOnlyCountTheOthers", Combine_WhenTheTargetIsSourceOfSomeVms_ShouldOnlyCountTheOthers),
            ("Combine_WhenAllGuestsStopped_ShouldAllowNodeAboveReserve", Combine_WhenAllGuestsStopped_ShouldAllowNodeAboveReserve),
            ("Combine_WhenOneGuestRunning_ShouldKeepReserve", Combine_WhenOneGuestRunning_ShouldKeepReserve),
            ("Combine_WhenSameRefusalForAllGuests_ShouldSayItOnceWithoutGuestName", Combine_WhenSameRefusalForAllGuests_ShouldSayItOnceWithoutGuestName));

        void Combine_WhenSeveralVmsMove_ShouldAddTheirRamOnTheTarget()
        {
            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 10 * Gb), Guest("b", "pve-1", 5 * Gb), Guest("c", "pve-1", 8 * Gb, running: false)],
                _Nodes, 20);

            var pve2 = plan.Candidates.Single(c => c.Node == "pve-2");
            Assert.Multiple(() =>
            {
                Assert.That(pve2.MemUsageAfter, Is.EqualTo(0.35).Within(0.001), "20 + 10 + 5 Go (VM arrêtée : rien)");
                Assert.That(pve2.Moving, Is.EqualTo(3));
                Assert.That(pve2.Recommended, Is.True, "la plus libre après migration");
                Assert.That(plan.MemToAbsorb, Is.EqualTo(15 * Gb));
                Assert.That(plan.SourceNodes, Is.EqualTo(new[] { "pve-1" }));
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-1").Reasons, Does.Contain(Messages.Placement_AllAlreadyThere));
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-3").Fits, Is.False, "70 + 15 Go dépasse la réserve de 20 %");
            });
        }

        void Combine_WhenProxmoxRefusesOneVm_ShouldRefuseTheNodeAndNameTheVm()
        {
            var refused = new PlacementConstraints(null, new Dictionary<string, IReadOnlyList<string>> { ["pve-2"] = ["Stockage absent du nœud : local-zfs"] });

            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 1 * Gb), Guest("db", "pve-1", 1 * Gb, constraints: refused)], _Nodes, 10);

            var pve2 = plan.Candidates.Single(c => c.Node == "pve-2");
            Assert.Multiple(() =>
            {
                Assert.That(pve2.Allowed, Is.False);
                Assert.That(pve2.Reasons, Does.Contain("db : Stockage absent du nœud : local-zfs"));
                Assert.That(plan.Candidates.Single(c => c.Recommended).Node, Is.EqualTo("pve-3"));
            });
        }

        void Combine_WhenAVmHasLocalResources_ShouldLeaveItOut()
        {
            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 2 * Gb), Guest("gpu", "pve-1", 30 * Gb, localResources: ["hostpci0"])], _Nodes, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Blocked, Is.EqualTo(new[] { "gpu (hostpci0)" }));
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-2").Moving, Is.EqualTo(1));
                Assert.That(plan.MemToAbsorb, Is.EqualTo(2 * Gb), "la VM bloquée ne compte pas");
            });
        }

        void Combine_WhenTheTargetIsSourceOfSomeVms_ShouldOnlyCountTheOthers()
        {
            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 10 * Gb), Guest("b", "pve-2", 10 * Gb)], _Nodes, 10);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-2").Moving, Is.EqualTo(1));
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-2").MemUsageAfter, Is.EqualTo(0.30).Within(0.001));
                Assert.That(plan.Candidates.Single(c => c.Node == "pve-3").Moving, Is.EqualTo(2));
            });
        }

        void Combine_WhenAllGuestsStopped_ShouldAllowNodeAboveReserve()
        {
            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 10 * Gb, running: false), Guest("b", "pve-1", 5 * Gb, running: false)], _Nodes, 20);

            var pve3 = plan.Candidates.Single(c => c.Node == "pve-3");
            Assert.Multiple(() =>
            {
                Assert.That(pve3.Fits, Is.True, "aucune RAM à absorber : la réserve ne refuse pas");
                Assert.That(pve3.Reasons, Is.Empty);
            });
        }

        void Combine_WhenOneGuestRunning_ShouldKeepReserve()
        {
            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 40 * Gb), Guest("b", "pve-1", 5 * Gb, running: false)], _Nodes, 20);

            var pve3 = plan.Candidates.Single(c => c.Node == "pve-3");
            Assert.Multiple(() =>
            {
                Assert.That(pve3.Fits, Is.False);
                Assert.That(pve3.Reasons, Has.Some.Contains("20"));
            });
        }

        void Combine_WhenSameRefusalForAllGuests_ShouldSayItOnceWithoutGuestName()
        {
            var maintenance = new PlacementConstraints(null, new Dictionary<string, IReadOnlyList<string>> { ["pve-2"] = ["en maintenance"] });
            var mixed = new PlacementConstraints(null, new Dictionary<string, IReadOnlyList<string>> { ["pve-2"] = ["en maintenance", "stockage absent"] });

            var plan = BulkMigrationPlanner.Combine([Guest("a", "pve-1", 1 * Gb, constraints: maintenance), Guest("b", "pve-1", 1 * Gb, constraints: mixed)],
                _Nodes, 10);

            var reasons = plan.Candidates.Single(c => c.Node == "pve-2").Reasons;
            Assert.Multiple(() =>
            {
                Assert.That(reasons.Count(r => r.Contains("en maintenance", StringComparison.Ordinal)), Is.EqualTo(1));
                Assert.That(reasons, Does.Contain("en maintenance"));
                Assert.That(reasons, Does.Contain("b : stockage absent"));
            });
        }
    }
}
