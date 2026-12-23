using System.Net;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake services as docker-compose.yml (demo profile) starts them (presentable demo and live demo together): settings that do not
///     contradict each other, a credible demo (varied load, at most one failure, two running tasks) and consistent names end to end.
/// </summary>
[TestFixture]
public sealed class FakeDemoComposeTests
{
    private static FakePveState Cluster(string service) => new(DemoCompose.Options(service));

    private static List<Dictionary<string, object?>> Nodes(FakePveState state) => state.Resources().Where(r => Equals(r["type"], "node")).ToList();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Network_WhenStartedLikeTheDemo_ShouldNameTheLilleSiteAndServeEveryAppliance", Network_WhenStartedLikeTheDemo_ShouldNameTheLilleSiteAndServeEveryAppliance),
            ("Addresses_WhenStartedLikeTheDemo_ShouldUseCredibleAliases", Addresses_WhenStartedLikeTheDemo_ShouldUseCredibleAliases),
            ("Pbs_WhenStartedLikeTheDemo_ShouldBeHealthyWithASingleFailedJob", Pbs_WhenStartedLikeTheDemo_ShouldBeHealthyWithASingleFailedJob),
            ("StoppedVms_WhenStartedLikeTheDemo_ShouldDeclareAFixedAddress", StoppedVms_WhenStartedLikeTheDemo_ShouldDeclareAFixedAddress),
            ("Tasks_WhenStartedLikeTheDemo_ShouldHaveTwoRunningTasksAndAtMostOneFailure", Tasks_WhenStartedLikeTheDemo_ShouldHaveTwoRunningTasksAndAtMostOneFailure),
            ("Paris_WhenStartedLikeTheDemo_ShouldProtectProductionVmsWithHa", Paris_WhenStartedLikeTheDemo_ShouldProtectProductionVmsWithHa),
            ("Clusters_WhenStartedLikeTheDemo_ShouldEachHaveThreeNodesAndBothDemoFlags", Clusters_WhenStartedLikeTheDemo_ShouldEachHaveThreeNodesAndBothDemoFlags),
            ("Nodes_WhenStartedLikeTheDemo_ShouldHaveVariedButSafeLoad", Nodes_WhenStartedLikeTheDemo_ShouldHaveVariedButSafeLoad),
            ("Lyon_WhenStartedLikeTheDemo_ShouldPlaceHaByRulesLikePve9", Lyon_WhenStartedLikeTheDemo_ShouldPlaceHaByRulesLikePve9));

        void Network_WhenStartedLikeTheDemo_ShouldNameTheLilleSiteAndServeEveryAppliance()
        {
            var api = DemoCompose.Environment(DemoCompose.Api);
            List<string[]> Entries(string prefix) =>
                api.Where(v => v.Key.StartsWith("Wilco__DemoNetwork__" + prefix + "__", StringComparison.Ordinal)).Select(v => v.Value.Split(';')).ToList();
            var tunnels = Entries("Tunnels");
            var devices = Entries("Devices");
            var firewalls = api.Where(v => v.Key.StartsWith("Wilco__DemoNetwork__Firewalls__", StringComparison.Ordinal) && v.Key.EndsWith("__Name", StringComparison.Ordinal))
                .Select(v => v.Value);
            var named = devices.Select(d => d[0]).Concat(firewalls).ToHashSet(StringComparer.Ordinal);
            var ends = tunnels.SelectMany(t => new[] { t[1], t[3] }).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(tunnels, Has.Count.EqualTo(3));
                Assert.That(ends.Where(e => !IPAddress.TryParse(e, out _)), Has.All.Matches<string>(e => named.Contains(e!)), "extrémité nommée : pare-feu ou appareil déclaré");
                Assert.That(ends, Has.None.EqualTo(devices.Single(d => d[0] == "Lille")[1]), "Lille par son nom, jamais par son IP");
                Assert.That(new[] { api["Wilco__DemoNetwork__Firewalls__0__Address"], api["Wilco__DemoNetwork__UnifiUrl"] }.Select(u => new Uri(u).Host),
                    Has.All.Matches<string>(h => DemoCompose.Aliases(DemoCompose.Services).Contains(h!)), "servis par le faux service");
                Assert.That(DemoCompose.Environment(DemoCompose.Services)["FAKEPVE_DEMO"], Is.EqualTo("1"), "tunnels établis, Lille en négociation");
            });
        }

        void Addresses_WhenStartedLikeTheDemo_ShouldUseCredibleAliases()
        {
            string[] services = [DemoCompose.Paris, DemoCompose.Lyon, DemoCompose.Metz, DemoCompose.Pbs];
            var hosts = new[] { "DEMO_DC1_URL", "DEMO_DC2_URL", "DEMO_DC3_URL", "DEMO_PBS_URL" }.Select(k => new Uri(DemoCompose.DotEnv[k]).Host).ToList();
            var descriptions = DemoCompose.Environment(DemoCompose.Api)
                .Where(v => v.Key.StartsWith("Wilco__Demo", StringComparison.Ordinal) && v.Key.EndsWith("__Description", StringComparison.Ordinal)).Select(v => v.Value);

            Assert.Multiple(() =>
            {
                Assert.That(hosts, Is.EqualTo(services.Select(s => DemoCompose.Aliases(s).Single())), "chaque URL vise l'alias de son faux service");
                Assert.That(services.SelectMany(DemoCompose.Aliases), Has.None.Contains("fake"));
                Assert.That(DemoCompose.Clusters.Select(s => DemoCompose.Options(s).PbsServer), Has.All.EqualTo(DemoCompose.Aliases(DemoCompose.Pbs).Single()),
                    "stockage pbs des clusters : l'alias du faux PBS");
                Assert.That(descriptions, Has.None.Contains("Faux").And.None.Contains("démonstration"));
            });
        }

        void Pbs_WhenStartedLikeTheDemo_ShouldBeHealthyWithASingleFailedJob()
        {
            var options = DemoCompose.Options(DemoCompose.Pbs);
            var pbs = new FakePbsState(options);
            var jobs = new[] { "verify", "prune", "sync", "gc" }.SelectMany(type => pbs.Jobs(options.TokenId, type)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(options is { IsPbs: true, LiveDemo: true, Showcase: true }, Is.True);
                Assert.That(pbs.DatastoreUsage(options.TokenId).Select(s => (double)(long)s["used"]! / (long)s["total"]!), Has.All.LessThan(0.85));
                Assert.That(pbs.DatastoreList(options.TokenId).Select(s => s["maintenance"]), Has.All.Null, "aucun mode maintenance");
                Assert.That(jobs.Count(j => !Equals(j["last-run-state"], "OK")), Is.EqualTo(1), "seule la synchronisation hors site échoue");
                Assert.That(options.PbsNamespaces, Is.EquivalentTo(DemoCompose.Clusters.Select(s => DemoCompose.Options(s).ClusterName)), "un namespace par cluster");
            });
        }

        void StoppedVms_WhenStartedLikeTheDemo_ShouldDeclareAFixedAddress()
        {
            Assert.Multiple(() =>
            {
                foreach (var service in new[] { DemoCompose.Paris, DemoCompose.Lyon })
                {
                    var state = Cluster(service);
                    var stopped = state.Resources().Where(r => Equals(r["type"], "qemu") && Equals(r["status"], "stopped") && Equals(r["template"], 0)).ToList();
                    Assert.That(stopped, Is.Not.Empty, service);
                    foreach (var vm in stopped)
                        Assert.That(state.Config(state.Guest((string)vm["node"]!, "qemu", (int)vm["vmid"]!)), Does.ContainKey("ipconfig0"), $"{service} {vm["name"]}");
                }
            });
        }

        void Tasks_WhenStartedLikeTheDemo_ShouldHaveTwoRunningTasksAndAtMostOneFailure()
        {
            var tasks = DemoCompose.Clusters.SelectMany(s => Cluster(s).Tasks(null, null, 1000)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(tasks.Where(t => !t.ContainsKey("status")).Select(t => t["type"]), Is.EquivalentTo(new[] { "vzdump", "qmclone" }),
                    "en cours : une sauvegarde (Paris) et le clonage du client en déploiement (Metz)");
                Assert.That(tasks.Count(t => t.TryGetValue("status", out var s) && !Equals(s, "OK")), Is.LessThanOrEqualTo(1), "au plus un échec");
                Assert.That(tasks.GroupBy(t => (t["node"], t["type"], t["id"], t["starttime"])).Where(g => g.Count() > 1).Select(g => g.Key), Is.Empty,
                    "pas deux historiques superposés");
            });
        }

        void Paris_WhenStartedLikeTheDemo_ShouldProtectProductionVmsWithHa()
        {
            var paris = Cluster(DemoCompose.Paris);
            var guests = paris.Resources().Where(r => r.ContainsKey("vmid"))
                .ToDictionary(r => $"{(Equals(r["type"], "lxc") ? "ct" : "vm")}:{r["vmid"]}", r => (string?)r["tags"] ?? "", StringComparer.Ordinal);
            var tags = paris.HaResources().Select(h => guests[(string)h["sid"]!]).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(tags, Has.Count.GreaterThanOrEqualTo(3));
                Assert.That(tags, Has.All.Contains("prod"));
            });
        }

        void Clusters_WhenStartedLikeTheDemo_ShouldEachHaveThreeNodesAndBothDemoFlags()
        {
            Assert.Multiple(() =>
            {
                foreach (var service in DemoCompose.Clusters)
                {
                    Assert.That(DemoCompose.Options(service) is { NodeCount: 3, Showcase: true, LiveDemo: true }, Is.True, service);
                    Assert.That(Nodes(Cluster(service)), Has.Count.EqualTo(3), service);
                }
            });
        }

        void Nodes_WhenStartedLikeTheDemo_ShouldHaveVariedButSafeLoad()
        {
            var ram = DemoCompose.Clusters.SelectMany(s => Nodes(Cluster(s))).Select(r => (double)(long)r["mem"]! / (long)r["maxmem"]!).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(ram, Has.All.InRange(0.15, 0.75), "ni vide ni près du seuil d'alerte de 80 %");
                Assert.That(ram.Max() - ram.Min(), Is.GreaterThan(0.3), "charges variées");
                Assert.That(ram.Max(), Is.GreaterThan(0.6), "un nœud bien chargé");
            });
        }

        void Lyon_WhenStartedLikeTheDemo_ShouldPlaceHaByRulesLikePve9()
        {
            var lyon = Cluster(DemoCompose.Lyon);

            Assert.Multiple(() =>
            {
                Assert.That(DemoCompose.Options(DemoCompose.Lyon).HaRules, Is.True, "le Labo montre les règles d'affinité de PVE 9");
                Assert.That(DemoCompose.Options(DemoCompose.Paris).HaRules, Is.False, "Paris garde les groupes (PVE 8)");
                Assert.That(lyon.HaResources(), Is.Not.Empty);
            });
        }
    }
}
