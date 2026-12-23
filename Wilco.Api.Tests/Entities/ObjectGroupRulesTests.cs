using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Object groups: core invariants.</summary>
[TestFixture]
public sealed class ObjectGroupRulesTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupMemberDto Sub(string groupId) => M(ObjectMemberType.Group, groupId);

    private static ObjectGroupDto G(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static Dictionary<string, ObjectGroupDto> Base(params ObjectGroupDto[] groups) => groups.ToDictionary(g => g.Id, StringComparer.Ordinal);

    private static AssignmentDto On(string profile, ScopeType scope, string? id) => new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id };

    private static IReadOnlyList<AccessGrant> Grants(IReadOnlyDictionary<string, ObjectGroupDto> groups, string profile, params string[] groupIds) =>
        AccessRules.Grants(groupIds.Select(id => On(profile, ScopeType.Group, id)), _Roles, groups);

    private static IEnumerable<(string, ScopeType, string?)> Keys(IEnumerable<AccessGrant> grants) =>
        grants.Select(g => (g.Capability, g.ScopeType, g.ScopeId)).OrderBy(k => k.Capability).ThenBy(k => k.ScopeType).ThenBy(k => k.ScopeId);

    private static GuestSummary Guest(int vmId, string? pool, string node = "pve1", string dc = "dc1") =>
        new() { DatacenterId = dc, DatacenterName = dc, VmId = vmId, Name = $"vm{vmId}", Node = node, Pool = pool };

    private static readonly Dictionary<string, ObjectGroupDto> _Dev = Base(
        G("dev", M(ObjectMemberType.Pool, "dc1/dev"), M(ObjectMemberType.Storage, "dc1/ceph-dev"), M(ObjectMemberType.Network, "dc1/devzone")),
        G("web", M(ObjectMemberType.Vm, "dc1/300")),
        G("res", M(ObjectMemberType.Storage, "dc1/nfs"), M(ObjectMemberType.Network, "dc1/lan")));

    [Test]
    public void Grants_WhenRoleIsGivenOnAnObjectGroup_ShouldGrantEachMember()
    {
        var grants = Grants(_Dev, Profiles.OperateurInfra, "dev");
        var power = AccessScope.Of(grants, Capabilities.VmPower);
        var backups = AccessScope.Of(grants, Capabilities.VmBackups);

        Assert.Multiple(() =>
        {
            Assert.That(power.CoversGuest("dc1", 101, "dev"), Is.True);
            Assert.That(backups.CoversStorage("dc1", "ceph-dev"), Is.True);
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).CoversNetwork("dc1", "devzone"), Is.True);
            Assert.That(power.CoversGuest("dc1", 102, "prod"), Is.False);
            Assert.That(backups.CoversStorage("dc1", "ceph-prod"), Is.False);
        });
    }

    [Test]
    public void Grants_WhenSeveralGroupsAreGiven_ShouldBeTheirUnion()
    {
        var both = Grants(_Dev, Profiles.OperateurInfra, "dev", "web");
        var union = Grants(_Dev, Profiles.OperateurInfra, "dev").Concat(Grants(_Dev, Profiles.OperateurInfra, "web")).DistinctBy(g => (g.Capability, g.ScopeType, g.ScopeId));

        Assert.That(Keys(both), Is.EqualTo(Keys(union)));
    }

    [Test]
    public void Grants_WhenAGroupHasOnlyResources_ShouldGrantUseAndNoVm()
    {
        var grants = Grants(_Dev, Profiles.AdminInfra, "res");

        Assert.Multiple(() =>
        {
            Assert.That(grants.Select(g => g.ScopeType).Distinct(), Is.EquivalentTo(new[] { ScopeType.Storage, ScopeType.Network }));
            Assert.That(grants.Where(g => g.ScopeType == ScopeType.Storage).Select(g => g.Capability), Is.EquivalentTo(ObjectGroupRules.StorageUse));
            Assert.That(grants.Where(g => g.ScopeType == ScopeType.Network).Select(g => g.Capability), Is.EquivalentTo(ObjectGroupRules.NetworkUse));
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).Filter([Guest(101, "dev"), Guest(102, null)]), Is.Empty);
            Assert.That(AccessScope.Of(grants, Capabilities.VmDisks).CoversStorage("dc1", "nfs"), Is.True);
            Assert.That(AccessScope.Of(grants, Capabilities.VmConfig).CoversNetwork("dc1", "lan"), Is.True);
        });
    }

    [Test]
    public void Grants_WhenAGroupHasAVmPool_ShouldCoverVmsAddedLater()
    {
        var scope = AccessScope.Of(Grants(_Dev, Profiles.LectureInfra, "dev"), Capabilities.Infrastructure);

        Assert.That(scope.Filter([Guest(101, "dev"), Guest(9999, "dev"), Guest(102, "prod")]).Select(g => g.VmId), Is.EqualTo(new[] { 101, 9999 }));
    }

    [Test]
    public void Grants_WhenAGroupHasAVmPool_ShouldAllowCreationInItButNotElsewhere()
    {
        var grants = Grants(_Dev, Profiles.AdminInfra, "dev");
        var create = AccessScope.Of(grants, Capabilities.VmCreate);
        var formerPool = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Pool, "dc1/dev")], _Roles);

        Assert.Multiple(() =>
        {
            Assert.That(create.Pools("dc1"), Is.EqualTo(new[] { "dev" }));
            Assert.That(create.CoversPool("dc1", "dev"), Is.True);
            Assert.That(create.CoversDatacenter("dc1"), Is.False);
            Assert.That(create.Pools("dc2"), Is.Empty);
            Assert.That(formerPool.Select(g => g.Capability), Does.Not.Contain(Capabilities.VmCreate), "l'ancien périmètre pool reste sans création");
        });
    }

    [Test]
    public void Grants_WhenAGroupMemberIsUnknown_ShouldIgnoreIt()
    {
        var groups = Base(G("g", M((ObjectMemberType)999, "dc1/x"), M(ObjectMemberType.Vm, ""), M(ObjectMemberType.Vm, "  "), Sub("missing"),
            M(ObjectMemberType.Vm, "dc1/300")));

        var grants = Grants(groups, Profiles.LectureInfra, "g", "nowhere");

        Assert.That(grants.Select(g => (g.ScopeType, g.ScopeId)).Distinct(), Is.EqualTo(new[] { (ScopeType.Vm, (string?)"dc1/300") }));
    }

    [Test]
    public void Grants_WhenAZoneIsAMember_ShouldCoverItsVnets()
    {
        var scope = AccessScope.Of(Grants(_Dev, Profiles.AdminInfra, "dev"), Capabilities.VmConfig);

        Assert.Multiple(() =>
        {
            Assert.That(scope.CoversNetwork("dc1", "devzone"), Is.True);
            Assert.That(scope.CoversNetwork("dc1", "devzone", "vnet1"), Is.True);
            Assert.That(scope.CoversNetwork("dc1", "devzone2", "vnet1"), Is.False, "préfixe de nom sans être la zone");
            Assert.That(scope.CoversNetwork("dc2", "devzone", "vnet1"), Is.False);
            Assert.That(scope.CoversBridge("dc1", "vmbr0"), Is.False);
        });
    }

    [Test]
    public void Grants_WhenABridgeIsAMember_ShouldCoverItsVlansOnly()
    {
        var groups = Base(G("b", M(ObjectMemberType.Network, AccessRules.NetworkScopeId("dc1", AccessRules.LocalNetworkZone, "vmbr1"))));
        var scope = AccessScope.Of(Grants(groups, Profiles.AdminInfra, "b"), Capabilities.VmConfig);

        Assert.Multiple(() =>
        {
            Assert.That(scope.CoversBridge("dc1", "vmbr1"), Is.True);
            Assert.That(scope.CoversBridge("dc1", "vmbr1", 20), Is.True);
            Assert.That(scope.CoversBridge("dc1", "vmbr0", 20), Is.False);
        });
    }

    private static readonly string[] _OpenedByWholeDatacenter = [Capabilities.LaboUse, Capabilities.Pbs, Capabilities.PbsOperate];

    [Test]
    public void Grants_WhenTheGroupIsAWholeDatacenter_ShouldEqualTheFormerDatacenterScope()
    {
        var groups = Base(ObjectGroupRules.ForDatacenter("dc-paris", "dc1", "Datacenter Paris"));

        foreach (var profile in new[] { Profiles.AdminInfra, Profiles.OperateurInfra, Profiles.LectureInfra, Profiles.OperateurClient, Profiles.SupportClient })
        {
            var former = AccessRules.Grants([On(profile, ScopeType.Datacenter, "dc1")], _Roles);
            // Only intended differences: the whole datacenter also opens its lab ("Use the Lab") and its PBS servers.
            var viaGroup = Grants(groups, profile, "dc-paris").Where(g => !_OpenedByWholeDatacenter.Contains(g.Capability)).ToList();
            Assert.That(Keys(viaGroup), Is.EqualTo(Keys(former)), profile);
        }
    }

    [Test]
    public void Grants_WhenAClientIsAMember_ShouldEqualTheFormerClientScope()
    {
        var groups = Base(G("acme", M(ObjectMemberType.Client, "client-acme")));

        foreach (var profile in new[] { Profiles.OperateurClient, Profiles.SupportClient, Profiles.AdminInfra })
        {
            var former = AccessRules.Grants([On(profile, ScopeType.Client, "client-acme")], _Roles);
            Assert.That(Keys(Grants(groups, profile, "acme")), Is.EqualTo(Keys(former)), profile);
        }
    }

    [Test]
    public void Grants_WhenGroupMembersAreDatacenterPoolOrVm_ShouldMatchTheFormerScopesOfTheSameObjects()
    {
        var groups = Base(G("mix", M(ObjectMemberType.Datacenter, "dc2"), M(ObjectMemberType.Pool, "dc1/dev"), M(ObjectMemberType.Vm, "dc1/300")));
        var former = AccessRules.Grants([On(Profiles.OperateurInfra, ScopeType.Datacenter, "dc2"), On(Profiles.OperateurInfra, ScopeType.Pool, "dc1/dev"),
            On(Profiles.OperateurInfra, ScopeType.Vm, "dc1/300")], _Roles);

        Assert.That(Keys(Grants(groups, Profiles.OperateurInfra, "mix").Where(g => !_OpenedByWholeDatacenter.Contains(g.Capability))), Is.EqualTo(Keys(former)));
    }

    [Test]
    public void Grants_WhenNoGroupCoversAnObject_ShouldNeverGrantIt()
    {
        var groups = Base(
            G("a", M(ObjectMemberType.Pool, "dc1/dev"), M(ObjectMemberType.Storage, "dc1/s1"), M(ObjectMemberType.Node, "dc1/pve1"), Sub("b")),
            G("b", M(ObjectMemberType.Vm, "dc1/300"), M(ObjectMemberType.Network, "dc1/z1"), M(ObjectMemberType.Iso, "dc1/cephfs:iso/a.iso"),
                M(ObjectMemberType.Template, "dc1/9000"), M(ObjectMemberType.PbsServer, "pbs1"), M(ObjectMemberType.FirewallProfile, "fw1")));
        var grants = Grants(groups, Profiles.AdminInfra, "a");

        foreach (var function in Capabilities.All)
        {
            var scope = AccessScope.Of(grants, function);
            Assert.Multiple(() =>
            {
                Assert.That(scope.IsEverything, Is.False, function);
                Assert.That(scope.CoversDatacenter("dc1"), Is.False, function);
                Assert.That(scope.CoversGuest("dc1", 301, "prod"), Is.False, function);
                Assert.That(scope.CoversGuest("dc2", 300, "dev"), Is.False, function);
                Assert.That(scope.CoversNode("dc1", "pve2"), Is.False, function);
                Assert.That(scope.CoversStorage("dc1", "s2"), Is.False, function);
                Assert.That(scope.CoversNetwork("dc1", "z2", "v"), Is.False, function);
                Assert.That(scope.CoversIso("dc1", "cephfs:iso/b.iso"), Is.False, function);
                Assert.That(scope.CoversTemplate("dc1", 9001, "prod"), Is.False, function);
                Assert.That(scope.CoversPbs("pbs2"), Is.False, function);
                Assert.That(scope.CoversDatastore("pbs2", "store"), Is.False, function);
                Assert.That(scope.CoversFirewallProfile("fw2"), Is.False, function);
                Assert.That(scope.CoversLaboEnvironment("env1"), Is.False, function);
            });
        }
    }

    [Test]
    public void Grants_WhenANodeIsAMember_ShouldOpenThatNodeAndNoVm()
    {
        var groups = Base(G("n", M(ObjectMemberType.Node, AccessRules.NodeScopeId("dc1", "pve1"))));
        var grants = Grants(groups, Profiles.AdminInfra, "n");
        var maintenance = AccessScope.Of(grants, Capabilities.NodesMaintenance);

        Assert.Multiple(() =>
        {
            Assert.That(maintenance.CoversNode("dc1", "pve1"), Is.True);
            Assert.That(maintenance.CoversNode("dc1", "pve2"), Is.False);
            Assert.That(maintenance.CoversDatacenter("dc1"), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).Filter([Guest(101, null, "pve1")]), Is.Empty);
            Assert.That(AccessScope.Of(grants, Capabilities.VmPower).IsEmpty, Is.True);
            Assert.That(AccessScope.Of(grants, Capabilities.Tools).IsEmpty, Is.True, "outils et cluster : datacenter entier seulement");
        });
    }

    [Test]
    public void Grants_WhenAPbsServerIsAMember_ShouldCoverItsDatastores()
    {
        var groups = Base(G("p", M(ObjectMemberType.PbsServer, "pbs1")), G("d", M(ObjectMemberType.Datastore, AccessRules.DatastoreScopeId("pbs2", "store"))));
        var server = AccessScope.Of(Grants(groups, Profiles.LectureInfra, "p"), Capabilities.Pbs);
        var store = AccessScope.Of(Grants(groups, Profiles.LectureInfra, "d"), Capabilities.Pbs);

        Assert.Multiple(() =>
        {
            Assert.That(server.CoversPbs("pbs1"), Is.True);
            Assert.That(server.CoversDatastore("pbs1", "store1"), Is.True);
            Assert.That(server.CoversDatastore("pbs1", "store1", "ns/a"), Is.True);
            Assert.That(server.CoversDatastore("pbs10", "store1"), Is.False);
            Assert.That(store.CoversDatastore("pbs2", "store"), Is.True);
            Assert.That(store.CoversDatastore("pbs2", "store", "ns"), Is.True);
            Assert.That(store.CoversDatastore("pbs2", "store2"), Is.False);
            Assert.That(store.CoversPbs("pbs2"), Is.False, "un datastore n'ouvre pas son serveur");
        });
    }

    [Test]
    public void Grants_WhenATemplateIsAMember_ShouldAllowCloningItButNotOperatingIt()
    {
        var groups = Base(G("t", M(ObjectMemberType.Template, "dc1/9000")));
        var grants = Grants(groups, Profiles.AdminInfra, "t");

        Assert.Multiple(() =>
        {
            Assert.That(AccessScope.Of(grants, Capabilities.VmCreate).CoversTemplate("dc1", 9000, null), Is.True);
            Assert.That(AccessScope.Of(grants, Capabilities.VmCreate).CoversTemplate("dc1", 9001, null), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.VmPower).CoversGuest("dc1", 9000, null), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).CoversGuest("dc1", 9000, null), Is.True, "listé et sa fiche ouverte");
            Assert.That(AccessScope.Of(grants, Capabilities.Infrastructure).CoversGuest("dc1", 9001, null), Is.False);
            Assert.That(AccessScope.Of(grants, Capabilities.VmCreate).CoversTemplate("dc1", 9002, "dev"), Is.False);
            Assert.That(AccessScope.Of(Grants(_Dev, Profiles.AdminInfra, "dev"), Capabilities.VmCreate).CoversTemplate("dc1", 9002, "dev"), Is.True,
                "un modèle rangé dans un pool membre");
        });
    }

    [Test]
    public void Allows_WhenOnlyATemplateMemberCoversTheVm_ShouldOpenCloningButNeverDeleteNorAnotherFunction()
    {
        var grants = Grants(Base(G("t", M(ObjectMemberType.Template, "dc1/9000"))), Profiles.AdminInfra, "t");
        AccessGrant[] forged = [new(Capabilities.VmConfig, ScopeType.Template, "dc1/9000", null)];
        AccessGrant[] datacenter = [new(Capabilities.VmCreate, ScopeType.Datacenter, "dc1", null)];

        Assert.Multiple(() =>
        {
            Assert.That(AccessRules.AllowsGuest(grants, Capabilities.VmCreate, "dc1", 9000, null), Is.True, "Cloner");
            Assert.That(AccessRules.AllowsGuestDelete(grants, "dc1", 9000, null), Is.False, "Supprimer (bloquant)");
            Assert.That(AccessRules.AllowsGuest(forged, Capabilities.VmConfig, "dc1", 9000, null), Is.False, "voir et cloner seulement");
            Assert.That(AccessRules.AllowsGuestDelete(datacenter, "dc1", 9000, null), Is.True, "le datacenter entier garde la suppression");
        });
    }

    [Test]
    public void Grants_WhenGlobalFunctionsAreGivenOnAGroup_ShouldNotGrantThem()
    {
        var grants = Grants(_Dev, Profiles.AdminInfra, "dev");
        var global = FunctionCatalog.All.Where(f => !ObjectGroupRules.ValidOnGroups(f.Id)).Select(f => f.Id).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(global, Does.Contain(Capabilities.RightsManage).And.Contain(Capabilities.Datacenters).And.Contain(Capabilities.SettingsManage));
            Assert.That(grants.Select(g => g.Capability).Intersect(global), Is.Empty);
        });
    }

    [Test]
    public void Grants_WhenBlockedAlongsideAGroup_ShouldGrantNothing() =>
        Assert.That(AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Group, "dev"), On(Profiles.Bloque, ScopeType.All, null)], _Roles, _Dev), Is.Empty);

    [Test]
    public void Grants_WhenGroupsAreNotProvided_ShouldIgnoreGroupAssignments() =>
        Assert.That(AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Group, "dev")], _Roles), Is.Empty);

    [Test]
    public void Grants_WhenAGroupContainsAGroup_ShouldGrantTheUnionOfBoth()
    {
        var groups = Base(G("parent", M(ObjectMemberType.Vm, "dc1/1"), Sub("child")), G("child", M(ObjectMemberType.Vm, "dc1/2")));
        var nested = Grants(groups, Profiles.OperateurInfra, "parent");
        var flat = AccessRules.Grants([On(Profiles.OperateurInfra, ScopeType.Vm, "dc1/1"), On(Profiles.OperateurInfra, ScopeType.Vm, "dc1/2")], _Roles);

        Assert.That(Keys(nested), Is.EqualTo(Keys(flat)));
    }

    [Test]
    public void Grants_WhenGroupsAreNestedTenDeep_ShouldStillExpandEveryMember()
    {
        var groups = Base([.. Enumerable.Range(0, 10).Select(i => G($"g{i}", i < 9 ? [M(ObjectMemberType.Vm, $"dc1/{i}"), Sub($"g{i + 1}")] : [M(ObjectMemberType.Vm, $"dc1/{i}")]))]);
        var scope = AccessScope.Of(Grants(groups, Profiles.LectureInfra, "g0"), Capabilities.Infrastructure);

        Assert.That(Enumerable.Range(0, 10).All(i => scope.CoversGuest("dc1", i, null)), Is.True);
    }

    [Test]
    public void Grants_WhenTheSameGroupIsReachedByTwoPaths_ShouldGrantItsMembersOnce()
    {
        var groups = Base(G("top", Sub("left"), Sub("right")), G("left", Sub("shared")), G("right", Sub("shared")), G("shared", M(ObjectMemberType.Vm, "dc1/7")));

        var grants = Grants(groups, Profiles.LectureInfra, "top");

        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupRules.Expand(groups, "top"), Has.Count.EqualTo(1));
            Assert.That(grants.Count(g => g.Capability == Capabilities.Infrastructure), Is.EqualTo(1));
        });
    }

    [Test]
    public void Expand_WhenStoredDataHoldsACycle_ShouldStopAndGrantEachMemberOnce()
    {
        var groups = Base(G("a", M(ObjectMemberType.Vm, "dc1/1"), Sub("b")), G("b", M(ObjectMemberType.Vm, "dc1/2"), Sub("a"), Sub("b")));

        var members = ObjectGroupRules.Expand(groups, "a");

        Assert.Multiple(() =>
        {
            Assert.That(members.Select(m => m.Id), Is.EquivalentTo(new[] { "dc1/1", "dc1/2" }));
            Assert.That(Grants(groups, Profiles.LectureInfra, "a", "b").Count(g => g.Capability == Capabilities.Infrastructure), Is.EqualTo(2));
        });
    }

    [Test]
    public void ExpandWithChains_WhenAMemberComesThroughNestedGroups_ShouldGiveTheShortestChain()
    {
        var groups = Base(G("lyon", Sub("dev"), Sub("long")), G("long", Sub("dev")), G("dev", M(ObjectMemberType.Vm, "dc1/web")));

        var leaf = ObjectGroupRules.ExpandWithChains(groups, "lyon").Single();

        Assert.That(leaf.Chain, Is.EqualTo(new[] { "lyon", "dev" }));
    }

    [Test]
    public void FindCycle_WhenAGroupIsAddedToItself_ShouldReturnThePath() =>
        Assert.That(ObjectGroupRules.FindCycle(Base(G("dev")), "dev", "dev"), Is.EqualTo(new[] { "dev", "dev" }));

    [Test]
    public void FindCycle_WhenTheLoopIsIndirect_ShouldNameEveryGroupOnThePath()
    {
        var groups = Base(G("dev", Sub("tests")), G("tests", Sub("qa")), G("qa", M(ObjectMemberType.Vm, "dc1/1")));

        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupRules.FindCycle(groups, "tests", "dev"), Is.EqualTo(new[] { "tests", "dev", "tests" }));
            Assert.That(ObjectGroupRules.FindCycle(groups, "qa", "dev"), Is.EqualTo(new[] { "qa", "dev", "tests", "qa" }));
            Assert.That(ObjectGroupRules.FindCycle(groups, G("qa", Sub("dev"))), Is.EqualTo(new[] { "qa", "dev", "tests", "qa" }));
        });
    }

    [Test]
    public void FindCycle_WhenThereIsNoLoop_ShouldReturnNothing()
    {
        var groups = Base(G("dev", Sub("tests")), G("tests"), G("prod"), G("loop1", Sub("loop2")), G("loop2", Sub("loop1")));

        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupRules.FindCycle(groups, "dev", "prod"), Is.Null);
            Assert.That(ObjectGroupRules.FindCycle(groups, "prod", "dev"), Is.Null);
            Assert.That(ObjectGroupRules.FindCycle(groups, "dev", "missing"), Is.Null);
            Assert.That(ObjectGroupRules.FindCycle(groups, "prod", "loop1"), Is.Null, "une boucle déjà en base ne bloque pas un autre groupe");
            Assert.That(ObjectGroupRules.FindCycle(groups, G("dev", Sub("tests"), Sub("prod"))), Is.Null);
        });
    }

    [Test]
    public void UsedBy_WhenAnObjectIsInANestedGroup_ShouldGiveEachGroupWithItsChain()
    {
        var groups = Base(G("lyon", Sub("dev")), G("all", Sub("lyon")), G("dev", M(ObjectMemberType.Vm, "dc1/300")), G("other", M(ObjectMemberType.Vm, "dc1/301")));

        var uses = ObjectGroupRules.UsedBy(groups, ObjectMemberType.Vm, "dc1/300");

        Assert.That(uses.Select(u => (u.GroupId, string.Join(">", u.Chain))),
            Is.EqualTo(new[] { ("dev", "dev"), ("lyon", "lyon>dev"), ("all", "all>lyon>dev") }));
    }

    [Test]
    public void UsedBy_WhenAGroupSitsInALoop_ShouldListEachParentOnceAndNeverItself()
    {
        var groups = Base(G("a", Sub("b")), G("b", Sub("a")), G("c", Sub("a")));

        Assert.That(ObjectGroupRules.UsedBy(groups, ObjectMemberType.Group, "a").Select(u => u.GroupId), Is.EquivalentTo(new[] { "b", "c" }));
    }

    [Test]
    public void CanContainGroups_WhenBuiltInForADatacenter_ShouldBeFalse() =>
        Assert.Multiple(() =>
        {
            Assert.That(ObjectGroupRules.CanContainGroups(ObjectGroupRules.ForDatacenter("dc-paris", "dc1", "Datacenter Paris")), Is.False);
            Assert.That(ObjectGroupRules.CanContainGroups(G("dev")), Is.True);
        });

    [Test]
    public void Catalog_WhenAMemberTypeIsListed_ShouldDeclareWhatItOpens()
    {
        foreach (var type in Enum.GetValues<ObjectMemberType>().Where(t => t != ObjectMemberType.Group))
        {
            Assert.That(ObjectGroupRules.Kinds.TryGetValue(type, out var kind), Is.True, type.ToString());
            Assert.That(kind!.Functions.Count > 0 && kind.Functions.All(FunctionCatalog.IsKnown), Is.True, type.ToString());
            Assert.That(ObjectGroupRules.Targets(M(type, "dc1/x")), Is.Not.Empty, type.ToString());
        }

        Assert.That(ObjectGroupRules.Kinds.ContainsKey(ObjectMemberType.Group), Is.False, "un groupe se déplie, il n'ouvre rien lui-même");
    }

    [Test]
    public void Within_WhenViewerHasTheWholeDatacenter_ShouldKeepGroupGrantsOfThatDatacenter()
    {
        var seen = Grants(_Dev, Profiles.AdminInfra, "dev");
        var own = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Datacenter, "dc1")], _Roles);

        Assert.That(Keys(AccessRules.Within(seen, own)), Is.EqualTo(Keys(seen)));
    }
}
