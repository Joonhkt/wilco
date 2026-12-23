using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Zone;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Free host RAM", pure core: reclaimable per VM and per node, exclusions with their reason, Windows more cautious,
///     steps, job order, reading of /proc/meminfo, summary, fixed commands recognized by the connector catalog.
/// </summary>
[TestFixture]
public sealed class RamReclaimRulesTests
{
    private const long Gib = ByteUnits.Gib;
    private static readonly RamReclaimMargins _Margins = new(10, 512);

    private static RamReclaimFacts Vm(int id = 101, string node = "pve1", string status = "running", string? os = "l26", string? balloon = null, bool agent = true,
        bool answers = true, long memoryMb = 32768, long? host = 30 * Gib, long? total = 32 * Gib, long? free = 22 * Gib, string? lockName = null,
        bool template = false, params string[] tags) =>
        new(id, $"vm-{id}", node, status, template, lockName, os, tags, memoryMb, balloon, agent, answers, host, 32 * Gib, total, free);

    [Test]
    public void FactsKey_WhenTheVmMovesStartsOrIsLocked_ShouldChangeButAlwaysBelongToItsVm()
    {
        var key = RamReclaimRules.FactsKey("dc", 101, "pve1", "running", null);
        Assert.Multiple(() =>
        {
            Assert.That(RamReclaimRules.FactsKey("dc", 101, "pve2", "running", null), Is.Not.EqualTo(key), "migrée");
            Assert.That(RamReclaimRules.FactsKey("dc", 101, "pve1", "stopped", null), Is.Not.EqualTo(key), "arrêtée");
            Assert.That(RamReclaimRules.FactsKey("dc", 101, "pve1", "running", "backup"), Is.Not.EqualTo(key), "verrouillée");
            Assert.That(RamReclaimRules.FactsKeyOf(key, "dc", 101), Is.True);
            Assert.That(RamReclaimRules.FactsKeyOf(key, "dc", 10), Is.False, "10 n'est pas 101");
            Assert.That(RamReclaimRules.FactsKeyOf(key, "d", 101), Is.False);
        });
    }

    [Test]
    public void Analyse_WhenScenarios_ShouldMatchPlancheAndProxmox() => Scenarios.Run(
        ("Linux : utilisé 10 Go + 10 % de marge, 30 Go vus par l'hôte → ≈ 19 Go récupérables, cache puis ballon", () =>
        {
            var v = RamReclaimRules.Analyse(Vm(), _Margins, cacheDropAvailable: true);
            Assert.That(v.Skip, Is.Null);
            Assert.That(v.GuestUsedBytes, Is.EqualTo(10 * Gib));
            Assert.That(v.TargetMb, Is.EqualTo(11264));
            Assert.That(v.RecoverableBytes, Is.EqualTo(30 * Gib - 11264L * ByteUnits.Mib));
            Assert.That(v.Method, Is.EqualTo(RamReclaimMethod.CacheThenBalloon));
        }),
        ("Windows : ballon seul, marge doublée (estimation plus petite)", () =>
        {
            var linux = RamReclaimRules.Analyse(Vm(), _Margins, true);
            var windows = RamReclaimRules.Analyse(Vm(os: "win11"), _Margins, true);
            Assert.That(windows.Method, Is.EqualTo(RamReclaimMethod.BalloonOnly));
            Assert.That(windows.RecoverableBytes, Is.LessThan(linux.RecoverableBytes));
        }),
        ("tag wilco-sans-vidage ou clé SSH absente : ballon seul", () =>
        {
            Assert.That(RamReclaimRules.Analyse(Vm(tags: RamReclaimRules.NoCacheTag), _Margins, true) is { Method: RamReclaimMethod.BalloonOnly, CacheExcluded: true });
            Assert.That(RamReclaimRules.Analyse(Vm(), _Margins, false).Method, Is.EqualTo(RamReclaimMethod.BalloonOnly));
        }),
        ("exclusions et leur raison, dans l'ordre du panneau", () =>
        {
            Assert.That(RamReclaimRules.Analyse(Vm(status: "stopped"), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.Stopped));
            Assert.That(RamReclaimRules.Analyse(Vm(lockName: "backup"), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.TemplateOrLocked));
            Assert.That(RamReclaimRules.Analyse(Vm(template: true), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.TemplateOrLocked));
            Assert.That(RamReclaimRules.Analyse(Vm(balloon: "0"), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.BalloonDisabled));
            Assert.That(RamReclaimRules.Analyse(Vm(answers: false), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoAgent));
            Assert.That(RamReclaimRules.Analyse(Vm(agent: false), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoAgent));
            Assert.That(RamReclaimRules.Analyse(Vm(total: null, free: null), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoBalloonDriver));
            // Silent driver (measurements never or no longer sent) or inconsistent measurements: ignored, never offered.
            Assert.That(RamReclaimRules.Analyse(Vm() with { BalloonStatsStale = true }, _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoBalloonDriver));
            Assert.That(RamReclaimRules.Analyse(Vm(total: 0, free: 0), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoBalloonDriver));
            Assert.That(RamReclaimRules.Analyse(Vm(free: 40 * Gib), _Margins, true).Skip, Is.EqualTo(RamReclaimSkip.NoBalloonDriver));
            var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            Assert.That(new[] { RamReclaimRules.BalloonStatsStaleAt(null, now, 60), RamReclaimRules.BalloonStatsStaleAt(0, now, 60),
                RamReclaimRules.BalloonStatsStaleAt(1_800_000_000 - 61, now, 60), RamReclaimRules.BalloonStatsStaleAt(1_800_000_000 - 60, now, 60),
                RamReclaimRules.BalloonStatsStaleAt(1_800_000_000 + 30, now, 60) }, Is.EqualTo(new[] { true, true, true, false, false }));
            Assert.That(RamReclaimRules.Analyse(Vm(balloon: "0"), _Margins, true).RecoverableBytes, Is.Zero);
        }),
        ("ballon absent de la config = actif ; agent « enabled=1,fstrim… » = actif", () =>
        {
            Assert.That(RamReclaimRules.BalloonEnabled(null), Is.True);
            Assert.That(RamReclaimRules.BalloonEnabled("2048"), Is.True);
            Assert.That(RamReclaimRules.AgentEnabled("enabled=1,fstrim_cloned_disks=1"), Is.True);
            Assert.That(RamReclaimRules.AgentEnabled("0"), Is.False);
        }),
        ("cible bornée au plancher et à la RAM attribuée ; rien à reprendre jamais négatif", () =>
        {
            Assert.That(RamReclaimRules.TargetMb(0, 4096, false, new RamReclaimMargins(0, 0)), Is.EqualTo(RamReclaimRules.FloorMb));
            Assert.That(RamReclaimRules.TargetMb(8 * Gib, 4096, false, _Margins), Is.EqualTo(4096));
            Assert.That(RamReclaimRules.RecoverableBytes(Gib, 4096), Is.Zero);
        }),
        ("sans memhost : la RAM du ballon compte pour l'hôte", () => Assert.That(RamReclaimRules.ProxmoxUsedBytes(Vm(host: null)), Is.EqualTo(32 * Gib))),
        ("cochée au-dessus du seuil seulement", () =>
        {
            var v = RamReclaimRules.Analyse(Vm(), _Margins, true);
            Assert.That(RamReclaimRules.Checked(v, 2 * Gib), Is.True);
            Assert.That(RamReclaimRules.Checked(v, 64 * Gib), Is.False);
        }),
        ("nœuds triés du plus récupérable au moins", () =>
        {
            var vms = new[] { Vm(101, "pve1", host: 12 * Gib), Vm(102, "pve2"), Vm(103, "pve2") }.Select(f => RamReclaimRules.Analyse(f, _Margins, true)).ToList();
            var nodes = RamReclaimRules.Nodes([new NodeSummary { DatacenterId = "dc", DatacenterName = "dc", Name = "pve1", MemTotal = 256 * Gib }], vms);
            Assert.That(nodes.Select(n => n.Node), Is.EqualTo(new[] { "pve2", "pve1" }));
            Assert.That(nodes[1].TotalBytes, Is.EqualTo(256 * Gib));
            Assert.That(nodes[0].Eligible, Is.EqualTo(2));
        }),
        ("ordre du job : un tour par nœud, le plus récupérable d'abord", () =>
        {
            var vms = new[] { Vm(101, "pve1", host: 14 * Gib), Vm(102, "pve1"), Vm(201, "pve2"), Vm(202, "pve2", host: 13 * Gib), Vm(301, "pve3", host: 12 * Gib) }
                .Select(f => RamReclaimRules.Analyse(f, _Margins, true));
            Assert.That(RamReclaimRules.Order(vms).Select(v => v.VmId), Is.EqualTo(new[] { 102, 201, 301, 101, 202 }));
        }),
        ("étapes : cache puis ballon gonflé puis rendu ; Windows sans cache", () =>
        {
            Assert.That(RamReclaimRules.Phases(RamReclaimMethod.CacheThenBalloon),
                Is.EqualTo(new[] { RamReclaimPhase.Cache, RamReclaimPhase.Inflate, RamReclaimPhase.Restore }));
            Assert.That(RamReclaimRules.Phases(RamReclaimMethod.BalloonOnly), Is.EqualTo(new[] { RamReclaimPhase.Inflate, RamReclaimPhase.Restore }));
        }),
        ("/proc/meminfo : MemTotal − MemAvailable ; illisible : null", () =>
        {
            Assert.That(RamReclaimRules.MeminfoUsedBytes("MemTotal:       32768000 kB\nMemFree:  1000 kB\nMemAvailable:   22768000 kB\n"),
                Is.EqualTo(10000000L * ByteUnits.Kib));
            Assert.That(RamReclaimRules.MeminfoUsedBytes("MemTotal: 1 kB"), Is.Null);
        }),
        ("bilan : rien rendu = échec, sous 80 % du prévu = partielle, sinon faite", () =>
        {
            Assert.That(RamReclaimRules.Outcome(10 * Gib, 0, 80), Is.EqualTo(RamReclaimOutcome.Failed));
            Assert.That(RamReclaimRules.Outcome(10 * Gib, 5 * Gib, 80), Is.EqualTo(RamReclaimOutcome.Partial));
            Assert.That(RamReclaimRules.Outcome(10 * Gib, 9 * Gib, 80), Is.EqualTo(RamReclaimOutcome.Done));
        }),
        ("part du datacenter : 4 Go récupérables d'un nœud filtré de 16 Go sur 64 Go en tout → 6,25 %, pas 25 %", () =>
        {
            RamReclaimNodeDto Node(string name, long total) => new(name, total, 0, 0, 0, 0, 0, 0);
            var all = new[] { Node("pve1", 16 * Gib), Node("pve2", 16 * Gib), Node("pve3", 32 * Gib) };
            Assert.That(RamReclaimRules.DatacenterShare(all, 4 * Gib), Is.EqualTo(0.0625));
            Assert.That(RamReclaimRules.DatacenterShare([], 4 * Gib), Is.Zero);
        }),
        ("RAM du nœud « après » : mesure en cours tant qu'elle n'a pas bougé, stable dès un demi-point, ou au délai", () =>
        {
            var wait = TimeSpan.FromSeconds(60);
            Assert.That(RamReclaimRules.NodeAfterSettled(0.78, 0.78, 615 * ByteUnits.Mib, TimeSpan.FromSeconds(2), wait), Is.False, "78 % → 78 % juste après le rendu");
            Assert.That(RamReclaimRules.NodeAfterSettled(0.78, null, 615 * ByteUnits.Mib, TimeSpan.FromSeconds(2), wait), Is.False, "illisible : on relit");
            Assert.That(RamReclaimRules.NodeAfterSettled(0.78, 0.77, 615 * ByteUnits.Mib, TimeSpan.FromSeconds(8), wait), Is.True, "a bougé");
            Assert.That(RamReclaimRules.NodeAfterSettled(0.78, 0.78, 615 * ByteUnits.Mib, wait, wait), Is.True, "délai passé : lu tel quel");
            Assert.That(RamReclaimRules.NodeAfterSettled(0.78, 0.78, 0, TimeSpan.Zero, wait), Is.True, "rien récupéré : rien à attendre");
        }),
        ("page dédiée : adresse et lecture de ?dc, ?node (un ou plusieurs) et ?seuil, aller-retour", () =>
        {
            Assert.That(AppLinks.RamReclaim("dc1"), Is.EqualTo("/tools/ram-reclaim?dc=" + AppLinks.Dc("dc1")));
            var link = AppLinks.RamReclaim("dc1", ["pve1", "pve 2"], 4);
            Assert.That(link, Does.EndWith("&node=pve1,pve%202&seuil=4"));
            Assert.That(RamReclaimRules.ParseNodes("pve1,pve 2, pve1,"), Is.EquivalentTo(new[] { "pve1", "pve 2" }));
            Assert.That(RamReclaimRules.ParseNodes(null), Is.Empty, "aucun nœud : tous");
            Assert.That(RamReclaimRules.ParseThreshold("4"), Is.EqualTo(4));
            Assert.That(RamReclaimRules.ParseThreshold("900"), Is.EqualTo(64), "plafonné comme dans la fenêtre");
            Assert.That(RamReclaimRules.ParseThreshold("-1"), Is.Null);
            Assert.That(RamReclaimRules.ParseThreshold("x"), Is.Null, "illisible : le seuil des réglages");
            Assert.That(AppLinks.RamReclaim(null), Is.EqualTo("/tools/ram-reclaim"));
        }),
        ("bouton du nœud au-dessus de 10 Go seulement", () =>
        {
            Assert.That(RamReclaimRules.ShowNodeButton(61 * Gib, 10), Is.True);
            Assert.That(RamReclaimRules.ShowNodeButton(9 * Gib, 10), Is.False);
        }),
        ("commandes fixes : vidage 1 à 3 reconnu par le catalogue, toute autre refusée", () =>
        {
            Assert.That(CatalogueVm.EstCommandeRam(RamReclaimRules.DropCommand(1)), Is.True);
            Assert.That(CatalogueVm.EstCommandeRam(RamReclaimRules.DropCommand(3)), Is.True);
            Assert.That(RamReclaimRules.DropCommand(9), Is.EqualTo(RamReclaimRules.DropCommand(3)));
            Assert.That(CatalogueVm.EstCommandeRam(RamReclaimRules.DropCommand(1) + "; reboot"), Is.False);
            Assert.That(CatalogueVm.EstCommandeRam("cat /proc/meminfo; rm -rf /"), Is.False);
        }));
}
