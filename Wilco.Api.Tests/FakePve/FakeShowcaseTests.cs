using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Presentable demo of the fake Proxmox and PBS (FAKEPVE_SHOWCASE): identical backups on both sides, varied task history,
///     metrics specific to each node ending on the current value, healthy Ceph in Metz, Lyon without Ceph.
/// </summary>
[TestFixture]
public sealed class FakeShowcaseTests
{
    private const string PbsToken = "wilco@pbs!wilco";

    private static FakePveState Pve(int seed, string cluster, string prefix, int nodes = 3) => new(new FakePveOptions
    {
        ClusterName = cluster, NodePrefix = prefix, Seed = seed, NodeCount = nodes, Showcase = true, CephFlags = seed == 1 ? ["noout"] : [],
        CephRecovery = TimeSpan.Zero
    });

    private static FakePbsState Pbs() => new(new FakePveOptions
    {
        Mode = "pbs", ClusterName = "pbs-paris", TokenId = PbsToken, TokenSecret = "secret", Showcase = true,
        PbsNamespaces = ["pve-paris", "pve-lyon", "pve-metz"]
    });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeRrd_WhenShowcase_ShouldDifferByNodeAndEndOnTheCurrentLoad", NodeRrd_WhenShowcase_ShouldDifferByNodeAndEndOnTheCurrentLoad),
            ("StorageContent_WhenShowcase_ShouldListTheSameBackupsAsThePbs", StorageContent_WhenShowcase_ShouldListTheSameBackupsAsThePbs),
            ("Rrd_WhenShowcase_ShouldEndOnTheCurrentCpuAndMemory", Rrd_WhenShowcase_ShouldEndOnTheCurrentCpuAndMemory),
            ("Tasks_WhenShowcase_ShouldMixSuccessesARunningBackupAndFewFailures", Tasks_WhenShowcase_ShouldMixSuccessesARunningBackupAndFewFailures),
            ("Resources_WhenShowcaseLyon_ShouldHaveNoCephStorage", Resources_WhenShowcaseLyon_ShouldHaveNoCephStorage),
            ("Groups_WhenShowcaseMetzNamespace_ShouldFollowTheClientVms", Groups_WhenShowcaseMetzNamespace_ShouldFollowTheClientVms),
            ("StorageContent_WhenShowcaseGatewayVm_ShouldListNoBackupThePbsDoesNotHold", StorageContent_WhenShowcaseGatewayVm_ShouldListNoBackupThePbsDoesNotHold),
            ("CephStatus_WhenShowcaseMetz_ShouldBeHealthy", CephStatus_WhenShowcaseMetz_ShouldBeHealthy));

        void NodeRrd_WhenShowcase_ShouldDifferByNodeAndEndOnTheCurrentLoad()
        {
            var pve = Pve(1, "pve-paris", "pve-node");
            var first = pve.NodeRrd("pve-node-01", "day");
            var second = pve.NodeRrd("pve-node-02", "day");
            var current = pve.Resources().First(r => Equals(r["id"], "node/pve-node-01"));

            Assert.Multiple(() =>
            {
                Assert.That(first.Select(p => p["iowait"]), Is.Not.EqualTo(second.Select(p => p["iowait"])));
                Assert.That(first[^1]["rootused"], Is.Not.EqualTo(second[^1]["rootused"]), "disque système propre au nœud");
                Assert.That((double)first[^1]["cpu"]!, Is.EqualTo((double)current["cpu"]!).Within(0.0001));
            });
        }

        void StorageContent_WhenShowcase_ShouldListTheSameBackupsAsThePbs()
        {
            var pve = Pve(1, "pve-paris", "pve-node");
            var node = (string)pve.Resources().First(r => Equals(r.GetValueOrDefault("vmid"), 101))["node"]!;

            var fromPve = pve.StorageContent(node, "pbs", "backup", 101).Select(b => (long)b["ctime"]!).Order().ToList();
            var fromPbs = Pbs().Snapshots(PbsToken, "backups", "pve-paris", "vm", "101").Select(s => (long)s["backup-time"]!).Order().ToList();

            Assert.Multiple(() =>
            {
                Assert.That(fromPve, Has.Count.EqualTo(11), "7 quotidiennes et 4 hebdomadaires");
                Assert.That(fromPve, Is.EqualTo(fromPbs));
            });
        }

        void Rrd_WhenShowcase_ShouldEndOnTheCurrentCpuAndMemory()
        {
            var pve = Pve(1, "pve-paris", "pve-node");
            var resource = pve.Resources().First(r => Equals(r.GetValueOrDefault("vmid"), 103));
            var guest = pve.Guest((string)resource["node"]!, "qemu", 103);

            var last = (Dictionary<string, object?>)pve.Rrd(guest, "hour")[^1];

            Assert.Multiple(() =>
            {
                Assert.That((double)last["cpu"]!, Is.EqualTo((double)resource["cpu"]!).Within(0.0001));
                Assert.That(Convert.ToDouble(last["mem"], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo((double)(long)resource["mem"]!));
            });
        }

        void Tasks_WhenShowcase_ShouldMixSuccessesARunningBackupAndFewFailures()
        {
            var tasks = Pve(1, "pve-paris", "pve-node").Tasks(null, null, 500);

            Assert.Multiple(() =>
            {
                Assert.That(tasks, Has.Count.InRange(25, 90), "passages de la sauvegarde nocturne compris (planificateur)");
                Assert.That(tasks.Select(t => (string)t["type"]!), Does.Contain("vzdump").And.Contain("qmsnapshot").And.Contain("qmigrate").And.Contain("aptupdate"));
                Assert.That(tasks.Count(t => !t.ContainsKey("endtime")), Is.EqualTo(1), "une sauvegarde manuelle en cours");
                Assert.That(tasks.Count(t => t.TryGetValue("status", out var status) && status is string s && s != "OK"), Is.InRange(1, 2));
            });
        }

        void Resources_WhenShowcaseLyon_ShouldHaveNoCephStorage()
        {
            var pve = Pve(2, "pve-lyon", "lyon-pve", nodes: 2);
            var resources = pve.Resources();

            Assert.Multiple(() =>
            {
                Assert.That(resources.Where(r => Equals(r["type"], "storage")).Select(r => r["plugintype"]), Has.None.EqualTo("rbd"));
                Assert.That(resources.Where(r => Equals(r["type"], "storage")).Select(r => r["storage"]), Does.Contain("local-zfs").And.Contain("nfs-lab"));
                Assert.That(() => pve.CephStatus("lyon-pve-01"), Throws.TypeOf<FakePveException>());
            });
        }

        void Groups_WhenShowcaseMetzNamespace_ShouldFollowTheClientVms()
        {
            var groups = Pbs().Groups(PbsToken, "backups", "pve-metz").Select(g => (string)g["backup-id"]!).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(groups, Does.Contain("5000").And.Contain("5021").And.Contain("5030"));
                Assert.That(groups, Does.Not.Contain("5051"), "la base de Fjord n'a pas de sauvegarde");
                Assert.That(groups, Does.Not.Contain("100"));
            });
        }

        void StorageContent_WhenShowcaseGatewayVm_ShouldListNoBackupThePbsDoesNotHold()
        {
            var pve = new FakePveState(new FakePveOptions
            {
                ClusterName = "pve-lyon", NodePrefix = "lyon-pve", Seed = 2, NodeCount = 2, Showcase = true, GatewayVm = true
            });

            Assert.That(pve.StorageContent("lyon-pve-01", "pbs", "backup", FakePveState.GatewayVmId), Is.Empty);
        }

        void CephStatus_WhenShowcaseMetz_ShouldBeHealthy()
        {
            var status = Pve(FakePveState.MetzSeed, "pve-metz", "metz-pve").CephStatus("metz-pve-01");

            Assert.That(((Dictionary<string, object?>)status["health"]!)["status"], Is.EqualTo("HEALTH_OK"));
        }
    }
}
