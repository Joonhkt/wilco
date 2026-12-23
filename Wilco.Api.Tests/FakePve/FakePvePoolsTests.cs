using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Pools of the fake Proxmox (real /pools format) and fake Metz cluster: one pool per client.</summary>
[TestFixture]
public sealed class FakePvePoolsTests
{
    private static FakePveState State(int seed = 1) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = seed, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Seed_WhenMetzCluster_ShouldOfferTheDeploymentTemplatesOutsideTheClientPools", Seed_WhenMetzCluster_ShouldOfferTheDeploymentTemplatesOutsideTheClientPools),
            ("Seed_WhenMetzCluster_ShouldPutEachClientInItsOwnPool", Seed_WhenMetzCluster_ShouldPutEachClientInItsOwnPool),
            ("UpdatePool_WhenVmsAddedThenRemoved_ShouldFollowAndRefuseToDeleteANonEmptyPool", UpdatePool_WhenVmsAddedThenRemoved_ShouldFollowAndRefuseToDeleteANonEmptyPool),
            ("Clone_WhenTargetNodeAndNonSharedTargetStorage_ShouldFailLikeProxmox", Clone_WhenTargetNodeAndNonSharedTargetStorage_ShouldFailLikeProxmox),
            ("Clone_WhenTemplateIsLocked_ShouldFailLikeProxmox", Clone_WhenTemplateIsLocked_ShouldFailLikeProxmox),
            ("Clone_WhenPoolGiven_ShouldAddTheCloneToThePool", Clone_WhenPoolGiven_ShouldAddTheCloneToThePool),
            ("Clone_WhenPoolIsUnknown_ShouldFailLikeProxmox", Clone_WhenPoolIsUnknown_ShouldFailLikeProxmox),
            ("Clone_WhenTargetNodeAndSharedStorage_ShouldPlaceTheCloneThere", Clone_WhenTargetNodeAndSharedStorage_ShouldPlaceTheCloneThere));

        void Seed_WhenMetzCluster_ShouldOfferTheDeploymentTemplatesOutsideTheClientPools()
        {
            var state = State(FakePveState.MetzSeed);
            var semaphore = new FakeSemaphoreState(new FakeServicesOptions(), new FakeMetzRegistry());
            var rules = System.Text.Json.Nodes.JsonNode.Parse((string)semaphore.Environment(FakeSemaphoreState.MetzProject, FakeSemaphoreState.DeploymentEnvironment)!["json"]!)!;

            var templates = state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 1).ToList();
            var appVm = state.Config(state.Guest("pve-node-01", "qemu", 9100));

            Assert.Multiple(() =>
            {
                Assert.That(templates.Select(t => (string)t["name"]!), Is.SupersetOf(new[] { (string)rules["template_app"]!, (string)rules["template_db"]! }),
                    "les templates nommés dans « .regles » existent (à côté des templates cloud-init)");
                Assert.That(templates.Any(t => t.ContainsKey("pool")), Is.False, "hors des pools des clients");
                Assert.That(templates.Select(t => (int)t["vmid"]!), Is.All.Not.InRange(5000, 5099), "hors des tranches de VMID des clients");
                Assert.That(appVm["scsi0"], Does.StartWith($"{(string)rules["storage"]!}:base-9100-disk-0"), "disque sur le stockage des règles");
            });
        }

        void Seed_WhenMetzCluster_ShouldPutEachClientInItsOwnPool()
        {
            var state = State(FakePveState.MetzSeed);

            var pools = state.Pools().Select(p => (string)p["poolid"]!).ToList();
            var acme = (List<Dictionary<string, object?>>)state.Pool("acme")["members"]!;

            Assert.Multiple(() =>
            {
                Assert.That(pools, Is.SupersetOf(FakePveState.MetzClients.Select(c => c.Code)));
                Assert.That(acme.Select(m => (string)m["name"]!), Is.EqualTo(new[] { "acme-app-01", "acme-db-01", "acme-web-01" }));
                Assert.That(state.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0).All(r => r.ContainsKey("pool")), Is.True,
                    "chaque VM d'un client est dans son pool");
                Assert.That(state.Resources().Count(r => r["type"] is "qemu" && r["template"] is 0), Is.EqualTo(35),
                    "quatorze clients dont cinq avec un serveur web, et deux déploiements inachevés (serveur seul)");
            });
        }

        void UpdatePool_WhenVmsAddedThenRemoved_ShouldFollowAndRefuseToDeleteANonEmptyPool()
        {
            var state = State();
            state.CreatePool("equipe-bi", "Équipe BI");

            state.UpdatePool("equipe-bi", null, "101,102", delete: false);
            var refused = Assert.Throws<FakePveException>(() => state.DeletePool("equipe-bi"));
            state.UpdatePool("equipe-bi", null, "101,102", delete: true);
            state.DeletePool("equipe-bi");

            Assert.Multiple(() =>
            {
                Assert.That(refused!.Message, Does.Contain("is not empty"));
                Assert.That(state.Pools().Select(p => p["poolid"]), Does.Not.Contain("equipe-bi"));
            });
        }

        void Clone_WhenTargetNodeAndNonSharedTargetStorage_ShouldFailLikeProxmox()
        {
            var state = State();
            var template = state.Guest("pve-node-01", "qemu", 9002);

            var error = Assert.Throws<FakePveException>(() => state.Clone(template, 500, "x", full: true, target: "pve-node-03", storage: "local-lvm"));
            state.Clone(template, 501, "y", full: true, target: "pve-node-01", storage: "local-lvm");

            Assert.Multiple(() =>
            {
                Assert.That(error!.Status, Is.EqualTo(500));
                Assert.That(error.Message, Is.EqualTo("can't clone to non-shared storage 'local-lvm'"));
                Assert.That(state.Config(state.Guest("pve-node-01", "qemu", 501))["scsi0"], Does.StartWith("local-lvm:vm-501-disk-"), "même nœud : accepté");
            });
        }

        void Clone_WhenTemplateIsLocked_ShouldFailLikeProxmox()
        {
            var state = State(FakePveState.MetzSeed);
            state.SetLock(9101, "backup");

            var error = Assert.Throws<FakePveException>(() => state.Clone(state.Guest("pve-node-01", "qemu", 9101), 5160, "gamma-db-01", full: true, pool: "acme"));
            state.SetLock(9101, null);
            state.Clone(state.Guest("pve-node-01", "qemu", 9101), 5160, "gamma-db-01", full: true, pool: "acme");

            Assert.Multiple(() =>
            {
                Assert.That(error!.Message, Is.EqualTo("VM 9101 is locked (backup)"));
                Assert.That(state.Config(state.Guest("pve-node-01", "qemu", 5160))["scsi0"], Does.StartWith("ceph-vm:vm-5160-disk-0"), "clone complet, une fois déverrouillé");
            });
        }

        void Clone_WhenPoolGiven_ShouldAddTheCloneToThePool()
        {
            var state = State();
            var template = state.Guest("pve-node-01", "qemu", 9002);

            state.Clone(template, 500, "ab-test-1", full: false, pool: "labo");

            var members = (List<Dictionary<string, object?>>)state.Pool("labo")["members"]!;
            Assert.That(members.Select(m => m["vmid"]), Is.EqualTo(new object[] { 500 }));
        }

        void Clone_WhenPoolIsUnknown_ShouldFailLikeProxmox()
        {
            var state = State();
            var template = state.Guest("pve-node-01", "qemu", 9002);

            var error = Assert.Throws<FakePveException>(() => state.Clone(template, 500, "x", full: false, pool: "inconnu"));

            Assert.That(error!.Message, Is.EqualTo("pool 'inconnu' does not exist"));
        }

        void Clone_WhenTargetNodeAndSharedStorage_ShouldPlaceTheCloneThere()
        {
            var state = State();
            var template = state.Guest("pve-node-01", "qemu", 9002);

            state.Clone(template, 500, "ab-test-1", full: false, pool: "labo", target: "pve-node-03");

            Assert.That(state.Guest("pve-node-03", "qemu", 500).Node, Is.EqualTo("pve-node-03"));
        }
    }
}
