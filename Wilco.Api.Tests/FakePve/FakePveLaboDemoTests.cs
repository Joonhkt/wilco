using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Demo lab in the fake Proxmox (FAKEPVE_LABO_DEMO): shared VMs of the "labo" pool and a template not yet opened.</summary>
[TestFixture]
public sealed class FakePveLaboDemoTests
{
    private static FakePveState Lyon(bool laboDemo) =>
        new(new FakePveOptions
        {
            ClusterName = "pve-lyon", NodePrefix = "lyon-pve", NodeCount = 2, Seed = 2, GatewayVm = true, LaboDemo = laboDemo, NodeMemoryGb = 96, TaskDuration = TimeSpan.Zero
        });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Seed_WhenLaboDemo_ShouldShareTwoRunningVmsInTheLaboPoolOnTwoNodesAndOfferASpareTemplate", Seed_WhenLaboDemo_ShouldShareTwoRunningVmsInTheLaboPoolOnTwoNodesAndOfferASpareTemplate),
            ("Seed_WhenNotLaboDemo_ShouldLeaveTheLaboPoolEmpty", Seed_WhenNotLaboDemo_ShouldLeaveTheLaboPoolEmpty));

        void Seed_WhenLaboDemo_ShouldShareTwoRunningVmsInTheLaboPoolOnTwoNodesAndOfferASpareTemplate()
        {
            var state = Lyon(laboDemo: true);

            var members = (List<Dictionary<string, object?>>)state.Pool("labo")["members"]!;
            var templates = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 1).Select(r => (int)r["vmid"]!).ToList();
            var nodes = state.Resources().Where(r => r["type"] is "node").ToList();

            Assert.Multiple(() =>
            {
                Assert.That(members.Select(m => (string)m["name"]!), Is.EqualTo(new[] { "labo-ad-commun", "labo-sql-2022" }));
                Assert.That(members.Select(m => (string)m["status"]!), Is.All.EqualTo("running"));
                Assert.That(members.Select(m => (string)m["node"]!).Distinct().Count(), Is.EqualTo(2), "une sur chaque nœud");
                Assert.That(templates, Does.Contain(FakePveState.LaboSpareTemplate), "un template de plus que ceux du labo");
                Assert.That(nodes.Select(n => (long)n["maxmem"]!), Is.All.EqualTo(96L << 30), "nœuds de 96 Go");
                Assert.That(nodes.Select(n => (long)n["mem"]! * 100 / (long)n["maxmem"]!), Is.All.LessThan(60), "de la place pour le parc du labo");
            });
        }

        void Seed_WhenNotLaboDemo_ShouldLeaveTheLaboPoolEmpty()
        {
            var state = Lyon(laboDemo: false);

            var members = (List<Dictionary<string, object?>>)state.Pool("labo")["members"]!;

            Assert.Multiple(() =>
            {
                Assert.That(members, Is.Empty);
                Assert.That(state.Resources().Any(r => r.GetValueOrDefault("vmid") is FakePveState.LaboSpareTemplate), Is.False);
            });
        }
    }
}
