using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Cluster flows evaluated per peer (address, list, alias), Ceph limited by interface or destination, output to the PBS.</summary>
[TestFixture]
public sealed class ClusterFlowsPeerTests
{
    private const string Cluster = "10.0.0.0/24";
    private const string Wilco = "192.168.50.10";
    private const string Pbs = "10.0.5.20";

    private static FirewallState State(string policyIn, IReadOnlyList<FirewallRuleDto>? rules = null, IReadOnlyList<FirewallIpSetDto>? sets = null,
        bool ceph = false, IReadOnlyList<string>? pbs = null, IReadOnlyList<string>? nodes = null, IReadOnlyList<FirewallAliasDto>? aliases = null) =>
        new(true, policyIn, rules ?? [], aliases ?? [], sets ?? [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(), Cluster, ceph, "ACCEPT", pbs, false, nodes);

    private static readonly FirewallRuleDto[] _WilcoAccess =
    [
        new() { Pos = 0, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "8006" },
        new() { Pos = 1, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "22" }
    ];

    private static readonly string[] _Nodes = ["10.0.0.1", "10.0.0.2", "10.0.0.3"];

    [Test]
    public void ClusterFlowsLost_WhenCorosyncDroppedFromOneNodeIp_ShouldReportCorosync()
    {
        var drop = new FirewallRuleDto { Pos = 0, Type = "in", Action = "DROP", Enabled = true, Source = "10.0.0.2", Proto = "udp", Dport = "5405:5412" };
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess), State("ACCEPT", [drop, .. _WilcoAccess])), Is.Not.Empty);
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, nodes: _Nodes), State("ACCEPT", [drop, .. _WilcoAccess], nodes: _Nodes)),
                Is.Not.Empty);
        });
    }

    [Test]
    public void ClusterFlowsLost_WhenApiDroppedFromIpSetOfNodeIps_ShouldReportApi()
    {
        var set = new FirewallIpSetDto { Name = "noeuds", Entries = [new() { Cidr = "10.0.0.2" }, new() { Cidr = "10.0.0.3" }] };
        var rule = new FirewallRuleDto { Pos = 2, Type = "in", Action = "DROP", Enabled = true, Source = "+dc/noeuds", Proto = "tcp", Dport = "8006,22" };
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, [set]), State("ACCEPT", [.. _WilcoAccess, rule], [set])), Is.Not.Empty);
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, [set], nodes: _Nodes), State("ACCEPT", [.. _WilcoAccess, rule], [set], nodes: _Nodes)),
                Is.Not.Empty);
        });
    }

    [Test]
    public void ClusterFlowsLost_WhenSshDroppedFromAnAliasOfOneNode_ShouldReportSsh()
    {
        FirewallAliasDto[] aliases = [new() { Name = "pve3", Cidr = "10.0.0.3" }];
        var rule = new FirewallRuleDto { Pos = 2, Type = "in", Action = "DROP", Enabled = true, Source = "dc/pve3", Proto = "tcp", Dport = "22" };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, nodes: _Nodes, aliases: aliases),
            State("ACCEPT", [.. _WilcoAccess, rule], nodes: _Nodes, aliases: aliases)), Is.Not.Empty);
    }

    [Test]
    public void ClusterFlowsLost_WhenNodesKnownAndDropTargetsAnotherMachineOfTheNetwork_ShouldReportNothing()
    {
        var rule = new FirewallRuleDto { Pos = 2, Type = "in", Action = "DROP", Enabled = true, Source = "10.0.0.200", Proto = "tcp", Dport = "8006" };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, nodes: _Nodes), State("ACCEPT", [.. _WilcoAccess, rule], nodes: _Nodes)), Is.Empty);
    }

    [TestCase("vmbr99", null)]
    [TestCase(null, "192.0.2.1")]
    public void ClusterFlowsLost_WhenCephAcceptIsScopedToWrongIfaceOrDest_ShouldReportCeph(string? iface, string? dest)
    {
        var accept = new FirewallRuleDto { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Macro = "Ceph", Source = Cluster, Iface = iface, Dest = dest };
        var after = State("DROP", [.. _WilcoAccess, accept], ceph: true);
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, ceph: true), after), Is.Not.Empty);
            Assert.That(ClusterFirewallRules.CephRuleMissing(after), Is.True);
        });
    }

    [Test]
    public void ClusterFlowsLost_WhenCephAcceptCoversTheClusterNetwork_ShouldReportNothing()
    {
        var accept = new FirewallRuleDto { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Macro = "Ceph", Source = Cluster, Dest = Cluster };
        var after = State("DROP", [.. _WilcoAccess, accept], ceph: true, nodes: _Nodes);
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, ceph: true, nodes: _Nodes), after), Is.Empty);
            Assert.That(ClusterFirewallRules.CephRuleMissing(after), Is.False);
        });
    }

    [Test]
    public void ClusterFlowsLost_WhenBackupDroppedWithNodeSource_ShouldReportBackup()
    {
        var drop = new FirewallRuleDto { Pos = 2, Type = "out", Action = "DROP", Enabled = true, Source = Cluster, Dest = Pbs, Proto = "tcp", Dport = "8007" };
        Assert.Multiple(() =>
        {
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, pbs: [Pbs]), State("ACCEPT", [.. _WilcoAccess, drop], pbs: [Pbs])), Is.Not.Empty);
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, pbs: [Pbs], nodes: _Nodes),
                State("ACCEPT", [.. _WilcoAccess, drop with { Source = "10.0.0.2" }], pbs: [Pbs], nodes: _Nodes)), Is.Not.Empty);
        });
    }

    [Test]
    public void ClusterFlowsLost_WhenCorosyncDroppedOutboundToOneNode_ShouldReportCorosync()
    {
        var drop = new FirewallRuleDto { Pos = 2, Type = "out", Action = "DROP", Enabled = true, Dest = "10.0.0.3", Proto = "udp", Dport = "5405:5412" };
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess, nodes: _Nodes), State("ACCEPT", [.. _WilcoAccess, drop], nodes: _Nodes)), Is.Not.Empty);
    }
}
