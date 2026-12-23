using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Guard of the cluster flows: a block limited to an interface that does not carry the cluster, the output policy on Ceph and
///     migration, the changed "local_network" alias, Ceph's dedicated network and corosync's second link.
/// </summary>
[TestFixture]
public sealed class ClusterFirewallFlowScopeTests
{
    private const string Cluster = "10.0.0.0/24";
    private const string Wilco = "192.168.50.10";
    private static readonly string[] _Nodes = ["10.0.0.1", "10.0.0.2", "10.0.0.3"];

    /// <summary>Management on vmbr0, public bridge on vmbr1, Ceph on vmbr2 (10.10.10.0/24), second corosync link on vmbr3 (10.20.0.0/24).</summary>
    private static readonly FirewallInterface[] _Interfaces =
    [
        .. Enumerable.Range(1, 3).SelectMany(n => new[]
        {
            new FirewallInterface("vmbr0", $"10.0.0.{n}/24"), new FirewallInterface("vmbr1", $"203.0.113.{n}/24"),
            new FirewallInterface("vmbr2", $"10.10.10.{n}/24"), new FirewallInterface("vmbr3", $"10.20.0.{n}/24")
        })
    ];

    private static readonly FirewallRuleDto[] _WilcoAccess =
    [
        new() { Pos = 0, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "8006" },
        new() { Pos = 1, Type = "in", Action = "ACCEPT", Enabled = true, Source = Wilco, Proto = "tcp", Dport = "22" }
    ];

    private static FirewallState State(string policyIn, IReadOnlyList<FirewallRuleDto> rules, bool ceph = false, string policyOut = "ACCEPT",
        IReadOnlyList<FirewallAliasDto>? aliases = null, bool insecure = false, IReadOnlyList<FirewallInterface>? interfaces = null,
        IReadOnlyList<string>? cephNetworks = null, IReadOnlyList<IReadOnlyList<string>>? links = null) =>
        new(true, policyIn, rules, aliases ?? [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(), Cluster, ceph, policyOut, [], insecure,
            _Nodes, interfaces ?? _Interfaces, cephNetworks, links, Cluster);

    private static FirewallRuleDto Drop(string? source = null, string? proto = null, string? dport = null, string? iface = null, string? macro = null) =>
        new() { Pos = 2, Type = "in", Action = "DROP", Enabled = true, Source = source, Proto = proto, Dport = dport, Iface = iface, Macro = macro };

    [Test]
    public void Lockout_WhenDropAllOnAnInterfaceWithoutClusterAddresses_ShouldAcceptIt()
    {
        var before = State("ACCEPT", _WilcoAccess);
        var after = State("ACCEPT", [.. _WilcoAccess, Drop(iface: "vmbr1")]);

        Assert.That(ClusterFirewallRules.Lockout(before, after, Wilco), Is.Null, "durcissement du pont public : rien du cluster n'y passe");
    }

    [Test]
    public void ClusterFlowsLost_WhenDropAllOnTheManagementInterface_ShouldReportTheFlows() =>
        Assert.That(ClusterFirewallRules.ClusterFlowsLost(State("ACCEPT", _WilcoAccess), State("ACCEPT", [.. _WilcoAccess, Drop(iface: "vmbr0")])),
            Does.Contain(Messages.Firewall_Flow_Api));

    [Test]
    public void ClusterFlowsLost_WhenInterfacesAreUnknown_ShouldStillCountAnInterfaceDrop()
    {
        var before = State("ACCEPT", _WilcoAccess, interfaces: []);
        var after = State("ACCEPT", [.. _WilcoAccess, Drop(iface: "vmbr1")], interfaces: []);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.Not.Empty, "interfaces illisibles : prudence");
    }

    [Test]
    public void ClusterFlowsLost_WhenPolicyOutDropsOnACephClusterWithInsecureMigration_ShouldReportCephAndMigration()
    {
        var cephIn = new FirewallRuleDto { Pos = 2, Type = "in", Action = "ACCEPT", Enabled = true, Macro = "Ceph", Source = Cluster };
        var migrationIn = new FirewallRuleDto { Pos = 3, Type = "in", Action = "ACCEPT", Enabled = true, Source = Cluster, Proto = "tcp", Dport = "60000:60050" };
        var before = State("DROP", [.. _WilcoAccess, cephIn, migrationIn], ceph: true, insecure: true);
        var after = before with { PolicyOut = "DROP" };

        var lost = ClusterFirewallRules.ClusterFlowsLost(before, after);

        Assert.That(lost, Is.EquivalentTo(new[] { Messages.Firewall_Flow_Ceph, Messages.Firewall_Flow_Migration }));
    }

    [Test]
    public void ClusterFlowsLost_WhenTheLocalNetworkAliasMovesAway_ShouldReportWhatProxmoxNoLongerOpens()
    {
        FirewallAliasDto[] moved = [new() { Name = "local_network", Cidr = "172.16.99.0/24" }];
        var before = State("DROP", _WilcoAccess);

        var after = ClusterFirewallRules.WithAliases(before, moved);

        Assert.Multiple(() =>
        {
            Assert.That(after.LocalNetwork, Is.EqualTo("172.16.99.0/24"));
            Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Does.Contain(Messages.Firewall_Flow_Api).And.Contain(Messages.Firewall_Flow_Corosync));
        });
    }

    [Test]
    public void WithAliases_WhenTheLocalNetworkAliasIsRemoved_ShouldFallBackToTheDetectedNetwork()
    {
        var aliased = State("DROP", _WilcoAccess, aliases: [new() { Name = "local_network", Cidr = "172.16.99.0/24" }]) with { LocalNetwork = "172.16.99.0/24" };

        Assert.That(ClusterFirewallRules.WithAliases(aliased, []).LocalNetwork, Is.EqualTo(Cluster));
    }

    [Test]
    public void ClusterFlowsLost_WhenCephIsDroppedOnItsDedicatedNetwork_ShouldReportCeph()
    {
        var before = State("ACCEPT", _WilcoAccess, ceph: true, cephNetworks: ["10.10.10.0/24"]);
        var after = State("ACCEPT", [.. _WilcoAccess, Drop("10.10.10.0/24", macro: "Ceph")], ceph: true, cephNetworks: ["10.10.10.0/24"]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.EqualTo(new[] { Messages.Firewall_Flow_Ceph }));
    }

    [Test]
    public void ClusterFlowsLost_WhenTheCephNetworkHasNoNodeAddress_ShouldJudgeCephOnTheNodeAddresses()
    {
        var before = State("ACCEPT", _WilcoAccess, ceph: true, cephNetworks: ["10.99.0.0/24"]);
        var after = State("ACCEPT", [.. _WilcoAccess, Drop("10.99.0.0/24", macro: "Ceph")], ceph: true, cephNetworks: ["10.99.0.0/24"]);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.Empty, "réseau de ceph.conf qu'aucun nœud ne porte : pas compté");
    }

    [Test]
    public void ClusterFlowsLost_WhenCorosyncLink1IsDropped_ShouldReportCorosync()
    {
        IReadOnlyList<string>[] links = [_Nodes, ["10.20.0.1", "10.20.0.2", "10.20.0.3"]];
        var before = State("ACCEPT", _WilcoAccess, links: links);
        var after = State("ACCEPT", [.. _WilcoAccess, Drop("10.20.0.0/24", "udp", "5405:5412")], links: links);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(before, after), Is.EqualTo(new[] { Messages.Firewall_Flow_Corosync }));
    }

    [Test]
    public void ClusterFlowsLost_WhenTheFirewallIsTurnedOnWithTwoCorosyncLinks_ShouldNotRefuseIt()
    {
        IReadOnlyList<string>[] links = [_Nodes, ["10.20.0.1", "10.20.0.2", "10.20.0.3"]];
        var on = State("DROP", _WilcoAccess, links: links);

        Assert.That(ClusterFirewallRules.ClusterFlowsLost(on with { Enabled = false }, on), Is.Empty, "Proxmox ouvre corosync vers les adresses de chaque lien");
    }

    [Test]
    public void CephNetworks_WhenCephConfNamesPublicAndClusterNetworks_ShouldReadBoth() =>
        Assert.That(ClusterFirewallRules.CephNetworks("[global]\n\tfsid = x\n\tpublic_network = 10.10.10.0/24\n\tcluster network = 10.30.0.0/24, 10.31.0.0/24\n"),
            Is.EqualTo(new[] { "10.10.10.0/24", "10.30.0.0/24", "10.31.0.0/24" }));
}
