using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Node member of an object group: it opens the pages and actions of this node only, never more.</summary>
[TestFixture]
public sealed class NodeMemberRulesTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _Roles = FunctionCatalog.DefaultRoleFunctions;

    private static ObjectGroupMemberDto M(ObjectMemberType type, string id) => new() { Type = type, Id = id };

    private static ObjectGroupDto G(string id, params ObjectGroupMemberDto[] members) => new() { Id = id, Name = id, Members = members };

    private static Dictionary<string, ObjectGroupDto> Base(params ObjectGroupDto[] groups) => groups.ToDictionary(g => g.Id, StringComparer.Ordinal);

    private static AssignmentDto On(string profile, ScopeType scope, string? id) => new() { PrincipalId = "p", Profile = profile, ScopeType = scope, ScopeId = id };

    private static readonly Dictionary<string, ObjectGroupDto> _Groups = Base(
        G("n1", M(ObjectMemberType.Node, AccessRules.NodeScopeId("dc1", "pve1"))),
        G("parent", M(ObjectMemberType.Group, "n1")),
        G("pool", M(ObjectMemberType.Pool, AccessRules.PoolScopeId("dc1", "dev"))));

    private static IReadOnlyList<AccessGrant> Grants(string profile, params string[] groupIds) =>
        AccessRules.Grants(groupIds.Select(id => On(profile, ScopeType.Group, id)), _Roles, _Groups);

    private static NodeAccessVerdict Decide(IReadOnlyList<AccessGrant> grants, string function, string dc, string node) =>
        NodeMemberRules.Decide(AccessScope.Of(grants, function), AccessScope.Of(grants, Capabilities.Infrastructure), dc, node);

    private static GuestSummary Guest(int vmId, string? pool, string node = "pve1") =>
        new() { DatacenterId = "dc1", DatacenterName = "dc1", VmId = vmId, Name = $"vm{vmId}", Node = node, Pool = pool };

    [Test]
    public void Decide_WhenNodeIsAMember_ShouldOpenThatNodeOnly()
    {
        var grants = Grants(Profiles.AdminInfra, "n1");
        Assert.Multiple(() =>
        {
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Allowed));
            Assert.That(Decide(grants, Capabilities.Infrastructure, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Allowed));
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc1", "pve2"), Is.EqualTo(NodeAccessVerdict.NodeHidden));
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc2", "pve1"), Is.EqualTo(NodeAccessVerdict.DatacenterHidden));
        });
    }

    [Test]
    public void Decide_WhenNodeIsInANestedGroup_ShouldOpenIt()
    {
        var grants = Grants(Profiles.AdminInfra, "parent");
        Assert.Multiple(() =>
        {
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Allowed));
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc1", "pve2"), Is.EqualTo(NodeAccessVerdict.NodeHidden));
        });
    }

    [Test]
    public void Decide_WhenNodeMemberHasAReadRole_ShouldSeeTheNodeButBeDeniedTheGesture()
    {
        var grants = Grants(Profiles.LectureInfra, "n1");
        Assert.Multiple(() =>
        {
            Assert.That(Decide(grants, Capabilities.Infrastructure, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Allowed));
            Assert.That(Decide(grants, Capabilities.NodesMaintenance, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Denied));
        });
    }

    [Test]
    public void Decide_WhenThePersonHasNoNodeGroup_ShouldAnswerAsBefore()
    {
        // Pool only: the datacenter appears, no node; refusal as before (403 "the whole datacenter"), never more open.
        var pool = Grants(Profiles.AdminInfra, "pool");
        var whole = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Datacenter, "dc1")], _Roles);
        var everything = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.All, null)], _Roles);
        Assert.Multiple(() =>
        {
            Assert.That(Decide(pool, Capabilities.NodesMaintenance, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Denied));
            Assert.That(Decide(pool, Capabilities.Infrastructure, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.Denied));
            Assert.That(Decide([], Capabilities.Infrastructure, "dc1", "pve1"), Is.EqualTo(NodeAccessVerdict.DatacenterHidden));
            Assert.That(Decide(whole, Capabilities.NodesMaintenance, "dc1", "pve9"), Is.EqualTo(NodeAccessVerdict.Allowed));
            Assert.That(Decide(everything, Capabilities.NodesMaintenance, "dc7", "pve9"), Is.EqualTo(NodeAccessVerdict.Allowed));
        });
    }

    [Test]
    public void Decide_WhenOnlyANodeIsAMember_ShouldNeverCoverTheWholeDatacenter()
    {
        var scope = AccessScope.Of(Grants(Profiles.AdminInfra, "n1"), Capabilities.NodesMaintenance);
        Assert.Multiple(() =>
        {
            Assert.That(scope.CoversDatacenter("dc1"), Is.False, "corosync, HA, Ceph global : datacenter entier seulement");
            Assert.That(scope.HasNodeIn("dc1"), Is.True);
            Assert.That(scope.HasNodeIn("dc2"), Is.False);
        });
    }

    // The on-screen wizard follows the API; node member: their node (none chosen: yes), never another nor the whole cluster.
    [Test]
    public void MayMaintain_WhenANodeMemberOpensTheWizard_ShouldFollowTheApi()
    {
        bool May(IReadOnlyList<AccessGrant> grants, string? node) => NodeMemberRules.MayMaintain(AccessScope.Of(grants, Capabilities.NodesMaintenance), "dc1", node);
        var node = Grants(Profiles.AdminInfra, "n1");
        var datacenter = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Datacenter, "dc1")], _Roles);

        Assert.Multiple(() =>
        {
            Assert.That(May(node, "pve1"), Is.True, "son nœud");
            Assert.That(May(node, null), Is.True, "aucun nœud choisi");
            Assert.That(May(node, "pve2"), Is.False, "autre nœud");
            Assert.That(May(node, MaintenancePlanner.ClusterChoice), Is.False, "tout le cluster");
            Assert.That(May(Grants(Profiles.AdminInfra, "pool"), null), Is.False, "un pool seul");
            Assert.That(May(datacenter, MaintenancePlanner.ClusterChoice), Is.True, "datacenter entier");
        });
    }

    // PO: applying the network of a member node cuts its VMs; allowed only if they are all the person's, otherwise the whole datacenter.
    [Test]
    public void MayApplyNetwork_WhenANodeMemberApplies_ShouldNeedEveryVmOfTheNode()
    {
        bool May(IReadOnlyList<AccessGrant> grants, params GuestSummary[] guests) => NodeMemberRules.MayApplyNetwork(
            AccessScope.Of(grants, Capabilities.NodesMaintenance), AccessScope.Of(grants, Capabilities.VmPower), "dc1", "pve1", guests);
        var node = Grants(Profiles.AdminInfra, "n1");
        var nodeAndPool = Grants(Profiles.AdminInfra, "n1", "pool");
        var datacenter = AccessRules.Grants([On(Profiles.AdminInfra, ScopeType.Datacenter, "dc1")], _Roles);
        var template = Guest(102, null) with { IsTemplate = true };

        Assert.Multiple(() =>
        {
            Assert.That(May(node), Is.True, "nœud vide");
            Assert.That(May(node, Guest(100, "dev")), Is.False, "une VM d'une autre personne");
            Assert.That(May(nodeAndPool, Guest(100, "dev"), Guest(200, null, "pve2"), template), Is.True, "toutes ses VM (autre nœud et modèle ignorés)");
            Assert.That(May(nodeAndPool, Guest(100, "dev"), Guest(101, null)), Is.False, "une seule VM hors de ses droits suffit");
            Assert.That(May(datacenter, Guest(100, "dev"), Guest(101, null)), Is.True, "datacenter entier");
            Assert.That(May(Grants(Profiles.AdminInfra, "pool"), Guest(100, "dev")), Is.False, "pas membre du nœud");
        });
    }

    [Test]
    public void Guests_WhenTheReaderHasOnlyTheNode_ShouldKeepNoVm()
    {
        var scope = AccessScope.Of(Grants(Profiles.AdminInfra, "n1"), Capabilities.Infrastructure);
        var shown = NodeMemberRules.Guests(scope, "dc1", [Guest(100, "dev"), Guest(101, null)]);
        Assert.That(shown, Is.Empty);
    }

    [Test]
    public void Guests_WhenTheReaderHasTheNodeAndAPool_ShouldKeepThePoolVmsOnly()
    {
        var scope = AccessScope.Of(Grants(Profiles.AdminInfra, "n1", "pool"), Capabilities.Infrastructure);
        var shown = NodeMemberRules.Guests(scope, "dc1", [Guest(100, "dev"), Guest(101, null)]);
        Assert.That(shown.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void Guests_WhenTheReaderHasTheWholeDatacenter_ShouldKeepEveryVm()
    {
        var scope = AccessScope.Of(AccessRules.Grants([On(Profiles.LectureInfra, ScopeType.Datacenter, "dc1")], _Roles), Capabilities.Infrastructure);
        Assert.That(NodeMemberRules.Guests(scope, "dc1", [Guest(100, "dev"), Guest(101, null)]), Has.Count.EqualTo(2));
    }

    [Test]
    public void Tasks_WhenTheReaderHasOnlyTheNode_ShouldHideTasksOfUnseenVms()
    {
        var scope = AccessScope.Of(Grants(Profiles.AdminInfra, "n1", "pool"), Capabilities.Infrastructure);
        TaskDto Task(string upid, string? target) => new() { Upid = upid, DatacenterId = "dc1", DatacenterName = "dc1", Node = "pve1", TargetId = target };
        var kept = NodeMemberRules.Tasks(scope, "dc1", [Task("a", "100"), Task("b", "101"), Task("c", null), Task("d", "999"), Task("e", "101@nas"), Task("f", "100@nas")],
            [Guest(100, "dev"), Guest(101, null)]);
        Assert.That(kept.Select(t => t.Upid), Is.EqualTo(new[] { "a", "c", "f" }), "999 : VM inconnue, cachée (prudent) ; « 101@nas » : image de la VM 101");
        // Mask before the limit, the window read goes up to the bound; the whole datacenter reads as before.
        Assert.That(NodeMemberRules.TaskReadCount(scope, "dc1", 50, 500), Is.EqualTo(500));
        Assert.That(NodeMemberRules.TaskReadCount(AccessScope.Everything, "dc1", 50, 500), Is.EqualTo(50));
    }

    // "View the operation" of a job they cannot read led to "Page not found"; the task stays, without a link.
    [Test]
    public void JobLinks_WhenTheJobIsNotReadable_ShouldDropTheLinkOnly()
    {
        TaskDto Task(string upid, string? job) => new() { Upid = upid, DatacenterId = "dc1", DatacenterName = "dc1", Node = "pve1", JobId = job, JobTitle = job, OperationNumber = job };

        // Number set without a linked job ("26A-104"): "Page not found" too.
        var linked = NodeMemberRules.JobLinks([Task("a", "mine"), Task("b", "other"), Task("c", null), Task("d", null) with { OperationNumber = "26A-104" }],
            id => id == "mine");

        Assert.That(linked.Select(t => (t.Upid, t.JobId, t.OperationNumber)),
            Is.EqualTo(new[] { ("a", "mine", "mine"), ("b", (string?)null, (string?)null), ("c", null, null), ("d", null, null) }), "n° d'opération : lien mort");
    }

    [Test]
    public void TaskText_WhenTheUpidNamesAHiddenNode_ShouldShowItMaskedAndKeepTheKey()
    {
        var mask = GuestMask.Of([], ["pve2"]);
        var task = new TaskDto { Upid = "UPID:pve2:00005CDE:00014CD8:6AF32EE1:qmigrate:211:svc@pam!app:", DatacenterId = "dc1", DatacenterName = "dc1", Node = "pve2" };

        var shown = NodeMemberRules.TaskText(task, mask);

        Assert.Multiple(() =>
        {
            Assert.That(shown.Upid, Is.EqualTo(task.Upid), "la clé du journal reste l'UPID réel");
            Assert.That(shown.UpidText, Does.Not.Contain("pve2").And.Not.Contain("svc@pam"));
            Assert.That(InfraMcpRules.Task(shown), Does.Not.Contain("pve2").And.Not.Contain("svc@pam"));
            Assert.That(NodeMemberRules.TaskText(task, GuestMask.None).UpidText, Is.Null);
        });
    }

    // The output of a "Node shell" named pve3 (outside their groups) and its IP.
    [Test]
    public void TaskText_WhenTheExitStatusNamesAHiddenNodeOrVm_ShouldMaskThemAndKeepHerNode()
    {
        var scope = AccessScope.Of(Grants(Profiles.AdminInfra, "n1"), Capabilities.Infrastructure);
        NodeSummary Node(string name, string ip) => new() { DatacenterId = "dc1", DatacenterName = "dc1", Name = name, Ip = ip };
        var mask = GuestMask.For(scope, "dc1", [Node("pve1", "10.0.0.1"), Node("pve3", "10.0.0.3")], [Guest(100, "dev", "pve3")]);
        var task = new TaskDto
        {
            Upid = "a", DatacenterId = "dc1", DatacenterName = "dc1", Node = "pve1",
            ExitStatus = "command 'termproxy --path /nodes/pve3 -o HostKeyAlias=pve3 root@10.0.0.3:22 vm100' failed on pve1 (10.0.0.1, 10.0.0.30)"
        };

        Assert.Multiple(() =>
        {
            Assert.That(NodeMemberRules.TaskText(task, mask).ExitStatus,
                Is.EqualTo("command 'termproxy --path /nodes/un autre nœud -o HostKeyAlias=un autre nœud root@un autre nœud:22 une autre VM' failed on pve1 (10.0.0.1, 10.0.0.30)"));
            Assert.That(GuestMask.For(AccessScope.Everything, "dc1", [Node("pve3", "10.0.0.3")], []).IsEmpty, Is.True, "datacenter entier : brut");
            // Old task of their VM on another node; its actions, VMs kept, node of their own VM named.
            Assert.That(NodeMemberRules.TaskText(task with { Node = "pve3" }, mask).Node, Is.EqualTo("un autre nœud"));
            Assert.That(GuestMask.For(scope, "dc1", [Node("pve3", "10.0.0.3")], [Guest(100, "dev", "pve3")], nodesOnly: true).Text("dev sur pve3"),
                Is.EqualTo("dev sur un autre nœud"));
            Assert.That(GuestMask.For(scope, "dc1", [Node("pve3", "10.0.0.3")], [Guest(100, "dev", "pve3")], new HashSet<int> { 100 }).IsEmpty, Is.True);
            // Value already masked before the insertion, the word "cluster" of the template stays; raw input always masked.
            Assert.That(GuestMask.AskedIn("Nœud « un autre nœud » inconnu : retiré du cluster", ["cluster"]), Is.Null);
            Assert.That(GuestMask.AskedIn("hostname lookup 'cluster' failed", ["cluster"]), Is.EqualTo(new[] { "cluster" }));
        });
    }

    [Test]
    public void Nodes_WhenTheReaderHasOneNode_ShouldKeepOnlyIt()
    {
        var scope = AccessScope.Of(Grants(Profiles.LectureInfra, "n1"), Capabilities.Infrastructure);
        Assert.Multiple(() =>
        {
            Assert.That(NodeMemberRules.Nodes(scope, "dc1", ["pve1", "pve2"]), Is.EqualTo(new[] { "pve1" }));
            Assert.That(NodeMemberRules.Nodes(AccessScope.Of(Grants(Profiles.LectureInfra, "pool"), Capabilities.Infrastructure), "dc1", ["pve1"]),
                Is.Empty, "sans nœud dans ses groupes : aucun nœud, comme avant");
        });
    }

    // The "Proxmox console" link targeted the address of a node outside their scope (entry point of the datacenter).
    [Test]
    public void ConsoleEntry_WhenTheEntryIsAHiddenNode_ShouldUseTheVmHostOrNoLink()
    {
        var mask = GuestMask.Of([], ["pve2", "10.0.0.2", "10.0.0.9"]);
        Assert.Multiple(() =>
        {
            Assert.That(NodeMemberRules.ConsoleEntry("https://10.0.0.2:8006", mask, "10.0.0.1"), Is.EqualTo("https://10.0.0.1:8006/"));
            Assert.That(NodeMemberRules.ConsoleEntry("https://10.0.0.2:8006", mask, null), Is.Null);
            Assert.That(NodeMemberRules.ConsoleEntry("https://10.0.0.2:8006", mask, "10.0.0.9"), Is.Null);
            Assert.That(NodeMemberRules.ConsoleEntry("https://10.0.0.1:8006", mask, "10.0.0.1"), Is.EqualTo("https://10.0.0.1:8006"));
            Assert.That(NodeMemberRules.ConsoleEntry("https://10.0.0.2:8006", GuestMask.None, null), Is.EqualTo("https://10.0.0.2:8006"));
        });
    }
}
