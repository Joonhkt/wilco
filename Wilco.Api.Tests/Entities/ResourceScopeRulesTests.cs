using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Resources usable by their object groups: networks, arrival pool, automatic node, reduced choices.</summary>
[TestFixture]
public sealed class ResourceScopeRulesTests
{
    private static readonly NetworkVnet[] _Vnets = [new("v200", null, 200, "vlans"), new("v201", null, 201, "vlans")];

    private static AccessScope Scope(params AccessGrant[] grants) => AccessScope.Of(grants, Capabilities.VmCreate);

    private static AccessGrant Grant(ScopeType type, string id) => new(Capabilities.VmCreate, type, id, null);

    [Test]
    public void CoversBridge_WhenTheBridgeIsAVnetOfAMemberZoneOrItself_ShouldCoverOnlyThose()
    {
        var zone = Scope(Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", "vlans")));
        var vnet = Scope(Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", "vlans", "v200")));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.CoversBridge(zone, "dc", "v201", null, _Vnets), Is.True);
            Assert.That(ResourceScopeRules.CoversBridge(vnet, "dc", "v200", null, _Vnets), Is.True);
            Assert.That(ResourceScopeRules.CoversBridge(vnet, "dc", "v201", null, _Vnets), Is.False);
            Assert.That(ResourceScopeRules.CoversBridge(vnet, "dc", "vmbr0", 100, _Vnets), Is.False);
        });
    }

    [Test]
    public void CoversBridge_WhenALocalBridgeVlanIsAMember_ShouldCoverThatVlanOnly()
    {
        var scope = Scope(Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", AccessRules.LocalNetworkZone, "vmbr0", 40)));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.CoversBridge(scope, "dc", "vmbr0", 40, _Vnets), Is.True);
            Assert.That(ResourceScopeRules.CoversBridge(scope, "dc", "vmbr0", 41, _Vnets), Is.False);
            Assert.That(ResourceScopeRules.CoversBridge(scope, "dc", "vmbr0", null, _Vnets), Is.False);
        });
    }

    [Test]
    public void CoversStorage_WhenNoStorageIsChosen_ShouldNeedEveryStorage()
    {
        var one = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));
        var all = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", ObjectGroupRules.Wildcard)));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.CoversStorage(one, "dc", "ceph-vm"), Is.True);
            Assert.That(ResourceScopeRules.CoversStorage(one, "dc", null), Is.False);
            Assert.That(ResourceScopeRules.CoversStorage(all, "dc", null), Is.True);
            Assert.That(ResourceScopeRules.CoversStorage(whole, "dc", "local-lvm"), Is.True);
        });
    }

    [Test]
    public void PoolRefusal_WhenRestricted_ShouldRequireOneOfHerPools()
    {
        var pool = Scope(Grant(ScopeType.Pool, AccessRules.PoolScopeId("dc", "acme")));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.PoolRefusal(pool, "dc", "acme"), Is.Null);
            Assert.That(ResourceScopeRules.PoolRefusal(pool, "dc", null), Is.Not.Null);
            Assert.That(ResourceScopeRules.PoolRefusal(pool, "dc", "boreal"), Does.Contain("boreal"));
            Assert.That(ResourceScopeRules.PoolRefusal(whole, "dc", null), Is.Null);
        });
    }

    private static NewVmNodeDto Node(string name, long freeGb, bool online = true) =>
        new() { Name = name, Online = online, MemTotal = 64L << 30, MemUsed = (64 - freeGb) << 30 };

    [Test]
    public void AutomaticNode_WhenSeveralNodesCarryWhatIsNeeded_ShouldPickTheOneWithTheMostFreeRam()
    {
        var nodes = new[] { Node("n1", 54), Node("n2", 24), Node("n3", 59) };

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.AutomaticNode(nodes, n => n is "n1" or "n2"), Is.EqualTo("n1"));
            Assert.That(ResourceScopeRules.AutomaticNode(nodes, n => n == "n2"), Is.EqualTo("n2"));
            Assert.That(ResourceScopeRules.AutomaticNode(nodes, _ => false), Is.Null);
        });
    }

    [Test]
    public void AutomaticNode_WhenTheFreestNodeIsOfflineOrTied_ShouldSkipItAndBreakTiesByName()
    {
        var nodes = new[] { Node("n3", 50, online: false), Node("n2", 40), Node("n1", 40) };

        Assert.That(ResourceScopeRules.AutomaticNode(nodes, _ => true), Is.EqualTo("n1"));
    }

    [Test]
    public void AutomaticNode_WhenOnlyTheFreeRamIsKnown_ShouldRankByIt()
    {
        // A person without the node only sees "name + free RAM": the same node comes out of these measurements and of the full ones.
        var reduced = new[] { new NewVmNodeDto { Name = "n1", Online = true, MemFree = 10 }, new NewVmNodeDto { Name = "n2", Online = true, MemFree = 30 } };

        Assert.That(ResourceScopeRules.AutomaticNode(reduced, _ => true), Is.EqualTo("n2"));
    }

    [Test]
    public void NodeAllowed_WhenRestrictedWithMemberNodes_ShouldKeepOnlyThoseNodes()
    {
        var create = Scope(Grant(ScopeType.Pool, AccessRules.PoolScopeId("dc", "acme")));
        var noNode = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, AccessRules.PoolScopeId("dc", "acme"), null)], Capabilities.Infrastructure);
        var oneNode = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Node, AccessRules.NodeScopeId("dc", "n1"), null)], Capabilities.Infrastructure);
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.NodeAllowed(create, noNode, "dc", "n2"), Is.True);
            Assert.That(ResourceScopeRules.NodeAllowed(create, oneNode, "dc", "n1"), Is.True);
            Assert.That(ResourceScopeRules.NodeAllowed(create, oneNode, "dc", "n2"), Is.False);
            Assert.That(ResourceScopeRules.NodeAllowed(whole, oneNode, "dc", "n2"), Is.True);
        });
    }

    [Test]
    public void Storages_WhenRestricted_ShouldKeepOnlyHerStoragesAndTheWholeDatacenterKeepsAll()
    {
        var one = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));
        string[] all = ["ceph-vm", "local-lvm", "nas"];

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.Storages(all, one, "dc", s => s), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(ResourceScopeRules.Storages(all, whole, "dc", s => s), Is.EqualTo(all));
        });
    }

    [Test]
    public void ShowsBackup_WhenItIsAnEarlierGuests_ShouldShowItOnlyToTheWholeDatacenter()
    {
        var one = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "nas")));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));
        var mine = new BackupDto { VolId = "nas:backup/a", Storage = "nas" };
        var earlier = mine with { OfEarlierGuest = true };

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.ShowsBackup(mine, one, "dc"), Is.True);
            Assert.That(ResourceScopeRules.ShowsBackup(earlier, one, "dc"), Is.False);
            Assert.That(ResourceScopeRules.ShowsBackup(earlier, whole, "dc"), Is.True);
        });
    }

    [Test]
    public void RestoreDefault_WhenAnOriginStorageIsOutsideHerGroups_ShouldPickHerFirstStorage()
    {
        var one = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "nas")));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));

        Assert.Multiple(() =>
        {
            Assert.That(ResourceScopeRules.RestoreDefault(one, "dc", ["ceph-test"], ["nas"]), Is.EqualTo("nas"));
            Assert.That(ResourceScopeRules.RestoreDefault(one, "dc", ["nas"], ["nas"]), Is.EqualTo(""), "d'origine : à elle");
            Assert.That(ResourceScopeRules.RestoreDefault(whole, "dc", ["ceph-test"], ["nas"]), Is.EqualTo(""), "datacenter entier");
            // The "Original storages" card is greyed out under the same rule.
            Assert.That(ResourceScopeRules.OriginAllowed(one, "dc", ["ceph-test"]), Is.False);
            Assert.That(ResourceScopeRules.OriginAllowed(whole, "dc", ["ceph-test"]), Is.True);
        });
    }

    [Test]
    public void Isos_WhenRestricted_ShouldKeepOnlyHerIsos()
    {
        var one = Scope(Grant(ScopeType.Iso, AccessRules.IsoScopeId("dc", "local:iso/a.iso")));

        Assert.That(ResourceScopeRules.Isos(new[] { "local:iso/a.iso", "local:iso/b.iso" }, one, "dc", i => i), Is.EqualTo(new[] { "local:iso/a.iso" }));
    }

    [Test]
    public void Networks_WhenRestricted_ShouldKeepHerVnetsAndBridgesOnly()
    {
        var scope = Scope(Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", "vlans", "v200")),
            Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", AccessRules.LocalNetworkZone, "vmbr1")));
        NetworkChoiceDto[] choices =
        [
            new() { Name = "v200" }, new() { Name = "v201" }, new() { Name = "vmbr0" }, new() { Name = "vmbr1" }
        ];

        Assert.That(ResourceScopeRules.Networks(choices, scope, "dc", _Vnets).Select(c => c.Name), Is.EqualTo(new[] { "v200", "vmbr1" }));
    }

    [Test]
    public void CloneOptions_WhenRestricted_ShouldReduceNodesAndStoragesAndRefuseTheSourceStorage()
    {
        var options = new CloneOptionsDto
        {
            Nodes =
            [
                new CloneNodeDto { Name = "n1", Storages = [new StorageSummary { DatacenterId = "dc", Storage = "ceph-vm", Node = "n1" }, new StorageSummary { DatacenterId = "dc", Storage = "nas", Node = "n1" }] },
                new CloneNodeDto { Name = "n2", Storages = [new StorageSummary { DatacenterId = "dc", Storage = "ceph-vm", Node = "n2" }] },
                new CloneNodeDto { Name = "n3", Storages = [new StorageSummary { DatacenterId = "dc", Storage = "nas", Node = "n3" }] }
            ]
        };
        var withNode = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));
        var infraN2 = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Node, AccessRules.NodeScopeId("dc", "n2"), null)], Capabilities.Infrastructure);
        var noNode = Scope(Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")));
        var whole = Scope(Grant(ScopeType.Datacenter, "dc"));

        var reduced = ResourceScopeRules.CloneOptions(options, withNode, infraN2, "dc");

        Assert.Multiple(() =>
        {
            Assert.That(reduced.Nodes.Select(n => n.Name), Is.EqualTo(new[] { "n2" }));
            Assert.That(reduced.Nodes[0].Storages.Select(s => s.Storage), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(reduced.SourceStorageAllowed, Is.False);
            // Without a member node: the only arrival node, under "(auto)" (n3 has none of their storages).
            Assert.That(ResourceScopeRules.CloneOptions(options, noNode, null, "dc").Nodes.Select(n => n.Name), Is.EqualTo(new[] { ResourceScopeRules.AutoNodeAlias }));
            Assert.That(ResourceScopeRules.CloneTarget(options, noNode, null, "dc"), Is.EqualTo("n1"));
            Assert.That(ResourceScopeRules.CloneOptions(options, whole, infraN2, "dc"), Is.SameAs(options));
        });
    }

    [Test]
    public void CloneUsed_WhenRestricted_ShouldKeepOnlyTheNamesAndNumbersOfVisibleVms()
    {
        var options = new CloneOptionsDto { UsedVmIds = [100, 101, 102], UsedNames = ["a", "secret", "mine"] };
        var visible = new[] { new GuestSummary { DatacenterId = "dc", DatacenterName = "dc", VmId = 101, Name = "mine" } };

        var reduced = ResourceScopeRules.CloneUsed(options, visible);

        Assert.Multiple(() =>
        {
            Assert.That(reduced.UsedVmIds, Is.EqualTo(new[] { 101 }), "jamais le n° d'une VM hors de ses groupes");
            Assert.That(reduced.UsedNames, Is.EqualTo(new[] { "mine" }));
        });
    }

    [Test]
    public void Options_WhenRestrictedWithoutNode_ShouldKeepHerResourcesAndNameNoNode()
    {
        var options = new NewVmOptionsDto
        {
            Vnets = [new NewVmVnetDto { Name = "v200" }, new NewVmVnetDto { Name = "v201" }],
            Bridges = [new NewVmBridgeDto("n1", "vmbr0")],
            Storages = [new NewVmStorageDto { Storage = "ceph-vm", Node = "n1" }, new NewVmStorageDto { Storage = "ceph-vm", Node = "n3" }, new NewVmStorageDto { Storage = "local-lvm", Node = "n1" }],
            Isos = [new NewVmIsoDto { VolId = "local:iso/a.iso", Node = "n1" }, new NewVmIsoDto { VolId = "local:iso/b.iso", Node = "n1" }],
            Cpu = new CpuChoiceDto { Hosts = 3, Unread = "n3", NodeModels = new Dictionary<string, string?> { ["n1"] = "EPYC", ["n3"] = "Xeon" } },
            Nodes =
            [
                new NewVmNodeDto { Name = "n1", Online = true, MemTotal = 100, MemUsed = 40, Cores = 8 },
                new NewVmNodeDto { Name = "n2", Online = false, MemTotal = 100 },
                new NewVmNodeDto { Name = "n3", Online = true, MemTotal = 100, MemUsed = 90 }
            ],
            UsedNames = ["secret-vm", "mine"]
        };
        var scope = AccessScope.Of(
        [
            Grant(ScopeType.Storage, AccessRules.StorageScopeId("dc", "ceph-vm")),
            Grant(ScopeType.Network, AccessRules.NetworkScopeId("dc", "vlans", "v200")),
            Grant(ScopeType.Iso, AccessRules.IsoScopeId("dc", "local:iso/a.iso"))
        ], Capabilities.VmCreate);

        var reduced = ResourceScopeRules.Options(options, scope, "dc", _Vnets, new Dictionary<int, string?>(), ["mine"]);
        var whole = ResourceScopeRules.Options(options, Scope(Grant(ScopeType.Datacenter, "dc")), "dc", _Vnets, new Dictionary<int, string?>(), []);

        Assert.Multiple(() =>
        {
            Assert.That(reduced.Vnets.Select(v => v.Name), Is.EqualTo(new[] { "v200" }));
            Assert.That(reduced.Bridges, Is.Empty, "pont hors de ses réseaux");
            // The only departure node (the freest), under "(auto)"; no node name nor host count.
            Assert.That(reduced.Storages.Select(s => $"{s.Storage}@{s.Node}"), Is.EqualTo(new[] { "ceph-vm@(auto)" }));
            Assert.That(reduced.Isos.Select(i => i.VolId), Is.EqualTo(new[] { "local:iso/a.iso" }));
            Assert.That(reduced.Nodes, Is.EqualTo(new[] { new NewVmNodeDto { Name = ResourceScopeRules.AutoNodeAlias, Online = true, MemFree = 60 } }));
            Assert.That(reduced.Cpu is { Hosts: 0, Unread: "un autre nœud" } && reduced.Cpu.NodeModels.Keys.SequenceEqual(["(auto)"]), Is.True);
            Assert.That(reduced.UsedNames, Is.EqualTo(new[] { "mine" }));
            Assert.That(reduced.NodesRestricted, Is.True);
            Assert.That(reduced.NodesPickable, Is.False);
            Assert.That(whole, Is.SameAs(options));
        });
    }

    [Test]
    public void Options_WhenHerTemplateSitsOnHerNodeWithoutKvm_ShouldKeepTheNodeName()
    {
        var options = new NewVmOptionsDto
        {
            Templates = [new CloudTemplateDto { VmId = 900, Node = "n1" }, new CloudTemplateDto { VmId = 901, Node = "n2" }],
            Nodes = [new NewVmNodeDto { Name = "n1", Online = true, NoKvm = true, MemTotal = 100 }, new NewVmNodeDto { Name = "n2", Online = true, MemTotal = 100 }]
        };
        var scope = Scope(Grant(ScopeType.Template, AccessRules.VmScopeId("dc", 900)), Grant(ScopeType.Template, AccessRules.VmScopeId("dc", 901)));
        var infra = AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Node, AccessRules.NodeScopeId("dc", "n1"), null)], Capabilities.Infrastructure);

        var reduced = ResourceScopeRules.Options(options, scope, "dc", _Vnets, new Dictionary<int, string?>(), [], infra);

        // Their node without KVM (no VM is born on it) stays named on its template; a node outside the scope, never.
        Assert.That(reduced.Templates.Select(t => t.Node), Is.EqualTo(new[] { "n1", "un autre nœud" }));
    }

    [Test]
    public void CpuChoice_WhenTheCallerReadsOnlyHerNode_ShouldCountNoHostAndNameNoOtherNode()
    {
        var cpu = new CpuChoiceDto { Hosts = 3, Unread = "n3", NodeModels = new Dictionary<string, string?> { ["n1"] = "EPYC", ["n3"] = "Xeon" } };

        var seen = ResourceScopeRules.CpuChoice(cpu, n => n == "n1");

        // VM page: neither the host count nor another node.
        Assert.That(seen is { Hosts: 0, Unread: "un autre nœud" } && seen.NodeModels.Keys.SequenceEqual(["n1"]), Is.True);
    }
}
