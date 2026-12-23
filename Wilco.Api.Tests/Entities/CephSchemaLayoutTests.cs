using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Diagram of the Ceph build: sites, zones, nodes, disks, copies per pool and alerts, from what is entered in the "Ceph sites" dialog.</summary>
[TestFixture]
public sealed class CephSchemaLayoutTests
{
    private const long Tb = 1_000_000_000_000;

    private static CephOsdHostDto Host(string name, string? site = null, string? zone = null, int disks = 2, string deviceClass = "ssd", long size = Tb) => new()
    {
        Name = name, Site = site, Zone = zone,
        Osds = [.. Enumerable.Range(0, disks).Select(i => new CephOsdDto { Id = name.Sum(c => c) * 10 + i, Name = $"osd.{i}", DeviceClass = deviceClass, Status = "up", In = true, Total = size })]
    };

    private static CephPoolDto Pool(string name, int size = 3, string? deviceClass = null, string? type = "replicated") =>
        new() { Name = name, Size = size, MinSize = 2, DeviceClass = deviceClass, Type = type };

    private static CephSitesRequest Ask(bool four = false, params (string Node, string? Site, string? Zone)[] nodes) =>
        new() { FourCopies = four, Nodes = [.. nodes.Select(n => new CephSiteAssignment { Node = n.Node, Site = n.Site, Zone = n.Zone })] };

    [Test]
    public void Build_WhenTwoSitesWithZones_ShouldDrawEverySiteZoneNodeAndDisk()
    {
        IReadOnlyList<CephOsdHostDto> hosts =
            [Host("pve1", "paris", "salle1", 3), Host("pve2", "paris", "salle2"), Host("pve3", "lyon", disks: 4), Host(global::Entities.Resources.Messages.Ceph_NoHost, disks: 9)];
        var schema = CephSchemaLayout.Build(Ask(), hosts, [Pool("vm")]);
        Assert.Multiple(() =>
        {
            Assert.That(schema.Sites.Select(s => s.Name), Is.EqualTo(["lyon", "paris"]));
            Assert.That(schema.Sites.Select(s => s.Nodes), Is.EqualTo([1, 2]));
            Assert.That(schema.Sites[1].Zones.Select(z => z.Name), Is.EqualTo(["salle1", "salle2"]));
            Assert.That(schema.Sites[1].Zones.SelectMany(z => z.Nodes).Sum(n => n.Chips.Count), Is.EqualTo(5), "le groupe des OSD hors hôte n'est pas un nœud");
            Assert.That(schema.Sites[0].Zones.Single().Name, Is.Null, "nœud sans zone : pas de cadre");
            Assert.That(schema.Sites[0].Zones.Single().Nodes.Single().Chips, Has.Count.EqualTo(4));
            Assert.That(schema.Domain, Is.EqualTo(CephFailureDomain.Site));
            Assert.That(schema.Sites.All(s => s.FailureDomain), Is.True);
            Assert.That(schema.Warnings, Is.Empty);
        });
    }

    [Test]
    public void Build_WhenTheFormChangesASite_ShouldDrawTheNodeInItsNewSite()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("pve1", "paris"), Host("pve2", "paris"), Host("pve3", "lyon")];
        var schema = CephSchemaLayout.Build(Ask(false, ("pve2", "lyon", null)), hosts, [Pool("vm")]);
        Assert.Multiple(() =>
        {
            Assert.That(schema.Sites.Single(s => s.Name == "paris").Nodes, Is.EqualTo(1));
            Assert.That(schema.Sites.Single(s => s.Name == "lyon").Nodes, Is.EqualTo(2));
        });
    }

    [Test]
    public void Build_WhenThreeSites_ShouldPutOneSolidCopyInEachSite()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a", "s1"), Host("b", "s2"), Host("c", "s3")];
        var pool = CephSchemaLayout.Build(Ask(), hosts, [Pool("vm"), Pool("ec", type: "erasure")]).Pools.Single();
        Assert.Multiple(() =>
        {
            Assert.That(pool.Markers.Select(m => m.Column), Is.EqualTo([0, 1, 2]));
            Assert.That(pool.Markers.Any(m => m.Floating || m.Missing), Is.False);
            Assert.That(pool.Size, Is.EqualTo(3));
            Assert.That(pool.PerSite, Is.EqualTo(1));
        });
    }

    [Test]
    public void Build_WhenFourSitesAndThreeCopies_ShouldLetCrushChooseTheSites()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a", "s1"), Host("b", "s2"), Host("c", "s3"), Host("d", "s4")];
        var pool = CephSchemaLayout.Build(Ask(), hosts, [Pool("vm", 5)]).Pools.Single();
        Assert.Multiple(() =>
        {
            Assert.That(pool.Size, Is.EqualTo(3), "3 copies au plus (min_size 2)");
            Assert.That(pool.Markers, Has.Count.EqualTo(4));
            Assert.That(pool.Markers.All(m => m.Floating), Is.True);
        });
    }

    [Test]
    public void Build_WhenTwoSites_ShouldDrawTwoPlusOneOrTwoPerSite()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a1", "s1"), Host("a2", "s1"), Host("b1", "s2"), Host("b2", "s2")];
        var three = CephSchemaLayout.Build(Ask(false), hosts, [Pool("vm")]).Pools.Single();
        var four = CephSchemaLayout.Build(Ask(true), hosts, [Pool("vm")]).Pools.Single();
        Assert.Multiple(() =>
        {
            Assert.That(three.Size, Is.EqualTo(3));
            Assert.That(three.Markers.Count(m => !m.Floating), Is.EqualTo(2), "une copie sûre par site");
            Assert.That(three.Markers.Count(m => m.Floating), Is.EqualTo(2), "la troisième : CRUSH choisit le site");
            Assert.That(four.Size, Is.EqualTo(4));
            Assert.That(four.Markers.Select(m => m.Column), Is.EqualTo([0, 0, 1, 1]));
            Assert.That(four.Markers.Any(m => m.Floating || m.Missing), Is.False);
            Assert.That(four.PerSite, Is.EqualTo(2));
        });
    }

    [Test]
    public void Build_WhenEverySiteHasTwoZones_ShouldSayTheTwoCopiesGoToTwoZones()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a1", "s1", "z1"), Host("a2", "s1", "z2"), Host("b1", "s2", "z3"), Host("b2", "s2", "z4")];
        Assert.That(CephSchemaLayout.Build(Ask(true), hosts, [Pool("vm")]).Pools.Single().ByZone, Is.True);
        Assert.That(CephSchemaLayout.Build(Ask(true), [Host("a1", "s1", "z1"), Host("a2", "s1"), Host("b1", "s2"), Host("b2", "s2")], [Pool("vm")]).Pools.Single().ByZone, Is.False);
    }

    [Test]
    public void Build_WhenOneSiteOrNone_ShouldPutOneCopyPerNodeWithoutSiteDomain()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a"), Host("b"), Host("c"), Host("d", disks: 0)];
        var schema = CephSchemaLayout.Build(Ask(), hosts, [Pool("vm")]);
        Assert.Multiple(() =>
        {
            Assert.That(schema.Domain, Is.EqualTo(CephFailureDomain.Node));
            Assert.That(schema.Sites, Has.Count.EqualTo(1));
            Assert.That(schema.Sites[0].Name, Is.Null);
            Assert.That(schema.Sites[0].FailureDomain, Is.False);
            Assert.That(schema.Sites[0].Zones.SelectMany(z => z.Nodes).All(n => n.FailureDomain && !n.NoSite), Is.True);
            Assert.That(schema.Pools.Single().Markers, Has.Count.EqualTo(3), "d n'a aucun disque : pas de copie");
            Assert.That(schema.Pools.Single().PerSite, Is.Null);
            Assert.That(schema.Warnings, Is.Empty, "aucun site : rien à dire d'un nœud sans site");
        });
    }

    [Test]
    public void Build_WhenTooFewNodesForTheCopies_ShouldMarkThePoolShortWithEmptyMarkers()
    {
        var schema = CephSchemaLayout.Build(Ask(), [Host("a"), Host("b")], [Pool("vm")]);
        var pool = schema.Pools.Single();
        Assert.Multiple(() =>
        {
            Assert.That(pool.Short, Is.True);
            Assert.That(pool.Markers.Count(m => m.Missing), Is.EqualTo(1));
            Assert.That(schema.Warnings, Has.Some.Matches<CephSchemaWarning>(w => w is { Kind: CephSchemaWarningKind.PoolShort, Subject: "vm", Needed: 3, Found: 2 }));
        });
    }

    [Test]
    public void Build_WhenANodeHasNoSiteWhileOthersDo_ShouldDrawItOutsideAndWarn()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a", "s1"), Host("b", "s2"), Host("c")];
        var schema = CephSchemaLayout.Build(Ask(), hosts, [Pool("vm")]);
        Assert.Multiple(() =>
        {
            Assert.That(schema.Sites.Select(s => s.Name), Is.EqualTo(["s1", "s2", null]));
            Assert.That(schema.Sites[2].FailureDomain, Is.False);
            Assert.That(schema.Sites[2].Zones.Single().Nodes.Single().NoSite, Is.True);
            Assert.That(schema.Warnings, Has.Some.Matches<CephSchemaWarning>(w => w is { Kind: CephSchemaWarningKind.NodeWithoutSite, Subject: "c" }));
            Assert.That(schema.Pools.Single().Markers.Select(m => m.Column).Distinct(), Is.EqualTo([0, 1]), "rien dans la colonne hors site");
        });
    }

    [Test]
    public void Build_WhenASiteIsMuchSmaller_ShouldWarnAboutUnequalCapacityAndNotWhenClose()
    {
        var unequal = CephSchemaLayout.Build(Ask(), [Host("a", "s1", size: 4 * Tb), Host("b", "s2", size: Tb)], [Pool("vm", 2)]);
        var close = CephSchemaLayout.Build(Ask(), [Host("a", "s1", size: 4 * Tb), Host("b", "s2", size: 3600_000_000_000)], [Pool("vm", 2)]);
        Assert.Multiple(() =>
        {
            Assert.That(unequal.Warnings, Has.Some.Matches<CephSchemaWarning>(w => w is { Kind: CephSchemaWarningKind.UnequalCapacity, Subject: "s2", Needed: 25 }));
            Assert.That(unequal.Sites.Single(s => s.Name == "s2").UnequalCapacity, Is.True);
            Assert.That(unequal.Sites.Single(s => s.Name == "s1").UnequalCapacity, Is.False);
            Assert.That(close.Warnings.Where(w => w.Kind == CephSchemaWarningKind.UnequalCapacity), Is.Empty);
        });
    }

    [Test]
    public void Build_WhenASiteHasNoDiskOrNoDiskOfThePoolClass_ShouldWarnAndDrawTheMissingCopy()
    {
        IReadOnlyList<CephOsdHostDto> hosts = [Host("a", "s1"), Host("b", "s2", deviceClass: "hdd"), Host("c", "s3", disks: 0)];
        var schema = CephSchemaLayout.Build(Ask(), hosts, [Pool("fast", deviceClass: "ssd")]);
        var markers = schema.Pools.Single().Markers;
        Assert.Multiple(() =>
        {
            Assert.That(schema.Warnings, Has.Some.Matches<CephSchemaWarning>(w => w is { Kind: CephSchemaWarningKind.SiteWithoutDisks, Subject: "s3" }));
            Assert.That(schema.Warnings, Has.Some.Matches<CephSchemaWarning>(w => w is { Kind: CephSchemaWarningKind.SiteTooFewDisks, Subject: "fast", Other: "s2", Needed: 1, Found: 0 }));
            Assert.That(markers.Select(m => m.Missing), Is.EqualTo([false, true, true]));
            Assert.That(schema.Pools.Single().Short, Is.True);
        });
    }

    [Test]
    public void Build_ShouldKeepEveryBoxInsideTheSchemaWithoutOverlap()
    {
        IReadOnlyList<CephOsdHostDto> hosts =
            [Host("a1", "s1", "z1", 7), Host("a2", "s1", "z1", 1), Host("a3", "s1", null, 0), Host("b1", "s2", "z2", 5), Host("c")];
        var schema = CephSchemaLayout.Build(Ask(), hosts, [Pool("p1"), Pool("p2"), Pool("p3")]);
        var nodes = schema.Sites.SelectMany(s => s.Zones.SelectMany(z => z.Nodes)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(nodes, Has.Count.EqualTo(5));
            Assert.That(schema.Sites.All(s => s.X >= 0 && s.X + s.W <= schema.Width && s.Y + s.H <= schema.PoolsTop), Is.True);
            Assert.That(schema.Sites.Zip(schema.Sites.Skip(1)).All(p => p.First.X + p.First.W <= p.Second.X), Is.True, "les sites ne se chevauchent pas");
            foreach (var site in schema.Sites)
            {
                var inside = site.Zones.SelectMany(z => z.Nodes).ToList();
                Assert.That(inside.All(n => n.X >= site.X && n.X + n.W <= site.X + site.W && n.Y + n.H <= site.Y + site.H), Is.True, "nœuds dans leur site");
                Assert.That(inside.SelectMany(n => n.Chips).All(c => inside.Any(n => c.X >= n.X && c.X + c.W <= n.X + n.W && c.Y >= n.Y && c.Y + c.H <= n.Y + n.H)), Is.True, "disques dans leur nœud");
                foreach (var zone in site.Zones)
                    Assert.That(zone.Nodes.Zip(zone.Nodes.Skip(1)).All(p => p.First.Y + p.First.H <= p.Second.Y), Is.True, "nœuds d'une zone l'un sous l'autre");
            }

            Assert.That(schema.Pools.Select(p => p.Y), Is.Ordered.Ascending);
            Assert.That(schema.Pools.All(p => p.Y >= schema.PoolsTop && p.Y + CephSchemaLayout.PoolRowHeight <= schema.Height), Is.True);
        });
    }

    [Test]
    public void Build_WhenNoPoolOrNoNode_ShouldStillGiveAnEmptySchema()
    {
        var none = CephSchemaLayout.Build(Ask(), [], []);
        var noPool = CephSchemaLayout.Build(Ask(), [Host("a", "s1"), Host("b", "s2")], []);
        Assert.Multiple(() =>
        {
            Assert.That(none.Sites, Is.Empty);
            Assert.That(none.Width, Is.GreaterThan(0));
            Assert.That(noPool.Pools, Is.Empty);
            Assert.That(noPool.Height, Is.GreaterThan(0));
        });
    }
}
