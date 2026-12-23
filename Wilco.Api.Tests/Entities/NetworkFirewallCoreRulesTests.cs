using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure cores of a node's network, SDN, firewall profiles and new host plan: edge cases of writing and computation.</summary>
[TestFixture]
public sealed class NetworkFirewallCoreRulesTests
{
    private static FirewallProfileResolved Resolved(string name, string? policyIn = null, string? policyOut = null) =>
        new(name.ToLowerInvariant(), name, [], policyIn, policyOut, true);

    [Test]
    public void Conflict_WhenThreeProfilesAndTheThirdDiffers_ShouldNameTheTwoInDisagreement()
    {
        var message = FirewallProfileRules.Conflict([Resolved("Alpha", "DROP"), Resolved("Beta", "DROP"), Resolved("Gamma", "ACCEPT")]);

        Assert.That(message, Does.Contain("Alpha").And.Contain("Gamma").And.Not.Contain("Beta"));
    }

    [Test]
    public void AnswerRequired_WhenPortsWithoutDefault_ShouldBeRequiredAndWithDefaultOnlyIfFlagged()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileRules.AnswerRequired(new FirewallProfileVariableDto { Name = "ports", Kind = FirewallProfileVariableKinds.Ports }), Is.True);
            Assert.That(FirewallProfileRules.AnswerRequired(new FirewallProfileVariableDto { Name = "ports", Kind = FirewallProfileVariableKinds.Ports, Default = "443" }), Is.False);
            Assert.That(FirewallProfileRules.AnswerRequired(new FirewallProfileVariableDto { Name = "src", Kind = FirewallProfileVariableKinds.Address }), Is.False);
            Assert.That(FirewallProfileRules.AnswerRequired(new FirewallProfileVariableDto { Name = "src", Kind = FirewallProfileVariableKinds.Address, Required = true }), Is.True);
        });
    }

    [Test]
    public void Form_WhenModifying_ShouldNotForceAutostart()
    {
        var modify = NodeNetworkEditRules.Form(new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr1", Ports = ["eno3"], Cidr = "192.0.2.10/24" });
        var create = NodeNetworkEditRules.Form(new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr2", Ports = ["eno4"] });

        Assert.Multiple(() =>
        {
            Assert.That(modify.Any(kv => kv.Key == "autostart"), Is.False);
            Assert.That(create.Single(kv => kv.Key == "autostart").Value, Is.EqualTo("1"));
        });
    }

    [Test]
    public void Management_WhenIpv6WrittenDifferently_ShouldBeRecognised()
    {
        IReadOnlyList<NodeInterfaceDto> interfaces = [new() { Name = "vmbr0", Type = "bridge", Cidr6 = "2001:DB8:0:0:0:0:0:A/64" }, new() { Name = "vmbr1", Type = "bridge", Cidr6 = "2001:db8:1::b/64" }];

        Assert.Multiple(() =>
        {
            Assert.That(NodeNetworkEditRules.Management(interfaces, new HashSet<string> { "2001:db8::a" }), Is.EqualTo(new[] { "vmbr0" }));
            Assert.That(NodeNetworkEditRules.Management(interfaces, new HashSet<string> { "2001:DB8:1:0::B" }), Is.EqualTo(new[] { "vmbr1" }));
        });
    }

    private static readonly IReadOnlyList<NodeInterfaceDto> _VlanNetwork =
    [
        new() { Name = "eth1", Type = "eth" },
        new() { Name = "eth2", Type = "eth" },
        new() { Name = "eth1.30", Type = "vlan", VlanId = 30, VlanRawDevice = "eth1" },
        new() { Name = "vlan40", Type = "vlan", VlanId = 40, VlanRawDevice = "eth2" }
    ];

    [TestCase("eth1")]
    [TestCase("eth2")]
    public void UserOf_WhenInterfaceCarriesVlan_ShouldRefuseJoin(string port)
    {
        var request = new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bond, Name = "bond1", Ports = [port], BondMode = "active-backup" };

        var reasons = NodeNetworkEditRules.EditRefusals(request, _VlanNetwork, [], []);

        Assert.That(NodeNetworkEditRules.UserOf(_VlanNetwork, port), Is.Not.Null);
        Assert.That(reasons, Has.Some.Contain(port));
    }

    [Test]
    public void EditRefusals_WhenABridgeAlreadyHoldsTheCardThatCarriesAVlan_ShouldStillAcceptItsOwnEdit()
    {
        IReadOnlyList<NodeInterfaceDto> network =
        [
            new() { Name = "bond0", Type = "bond", Slaves = ["eth1"] },
            new() { Name = "eth1", Type = "eth" },
            new() { Name = "vmbr1", Type = "bridge", BridgePorts = ["bond0"], Cidr = "192.0.2.5/24" },
            new() { Name = "bond0.30", Type = "vlan", VlanId = 30, VlanRawDevice = "bond0" }
        ];

        var reasons = NodeNetworkEditRules.EditRefusals(new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr1", Ports = ["bond0"], Cidr = "192.0.2.5/24" },
            network, [], []);

        Assert.That(reasons, Is.Empty);
    }

    [Test]
    public void DeleteRefusals_WhenAVlanUsesTheCard_ShouldSayItOnce()
    {
        IReadOnlyList<NodeInterfaceDto> network =
        [
            new() { Name = "bond0", Type = "bond", Slaves = ["eth1"] }, new() { Name = "eth1", Type = "eth" },
            new() { Name = "bond0.30", Type = "vlan", VlanId = 30, VlanRawDevice = "bond0" }
        ];

        Assert.That(NodeNetworkEditRules.DeleteRefusals("bond0", network, [], []), Has.Count.EqualTo(1));
    }

    private static string? Reserve(string cidr, string ip, string? gateway = null) =>
        SdnIpamRules.ReserveError(new SdnIpRequest { Ip = ip }, [new SdnSubnetDto { Cidr = cidr, Gateway = gateway }], []);

    [TestCase("10.0.0.0/8", "10.5.6.7")]
    [TestCase("10.0.0.0/8", "10.255.255.254")]
    [TestCase("172.16.0.0/12", "172.20.200.9")]
    [TestCase("10.0.0.0/16", "10.0.255.254")]
    [TestCase("192.0.2.0/24", "192.0.2.10")]
    public void ReserveError_WhenIpInLargeSubnet_ShouldAccept(string cidr, string ip) => Assert.That(Reserve(cidr, ip), Is.Null);

    [TestCase("10.0.0.0/8", "10.0.0.0")]
    [TestCase("10.0.0.0/8", "10.255.255.255")]
    [TestCase("10.0.0.0/8", "11.0.0.1")]
    [TestCase("192.0.2.0/24", "192.0.2.0")]
    [TestCase("192.0.2.0/24", "192.0.2.255")]
    [TestCase("192.0.2.0/31", "192.0.2.1")]
    public void ReserveError_WhenIpIsNetworkBroadcastOrOutside_ShouldRefuse(string cidr, string ip) => Assert.That(Reserve(cidr, ip), Is.Not.Null);

    [TestCase("2001:DB8:10::/64")]
    [TestCase("2001:0db8:0010:0000:0000:0000:0000:0000/64")]
    [TestCase("2001:db8:10::/64")]
    public void Subnet_WhenIpv6WrittenInAnyCase_ShouldAccept(string cidr) => Assert.That(SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr }), Is.Null);

    [TestCase("2001:DB8:10::1/64")]
    [TestCase("10.0.0.5/24")]
    public void Subnet_WhenHostBitsAreSet_ShouldRefuse(string cidr) => Assert.That(SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr }), Is.Not.Null);

    [Test]
    public void FromAgent_WhenIpv4LinkLocal_ShouldBeExcludedLikeIpv6()
    {
        using var json = JsonDocument.Parse("""
            { "result": [
              { "name": "Ethernet", "ip-addresses": [ { "ip-address": "169.254.37.5" }, { "ip-address": "fe80::1" } ] },
              { "name": "ens18", "ip-addresses": [ { "ip-address": "192.0.2.77" } ] }
            ] }
            """);

        Assert.That(GuestIpParser.AddressesFromAgent(json.RootElement).Select(a => a.Address), Is.EqualTo(new[] { "192.0.2.77" }));
    }

    [Test]
    public void GroupDeleteRefusal_WhenAVmFirewallWasUnreadable_ShouldRefuse()
    {
        var partial = new FirewallGroupUsageDto { Group = "web", Partial = true };
        var used = new FirewallGroupUsageDto { Group = "web", Nodes = ["pve1"], Partial = true };

        Assert.Multiple(() =>
        {
            Assert.That(FirewallGuardRules.GroupDeleteRefusal(partial, "web", ""), Is.Not.Null);
            Assert.That(FirewallGuardRules.GroupDeleteRefusal(used, "web", "pve1"), Does.Contain("web"));
            Assert.That(FirewallGuardRules.GroupDeleteRefusal(new FirewallGroupUsageDto { Group = "web" }, "web", ""), Is.Null);
            Assert.That(FirewallGuardRules.GroupDeleteRefusal(null, "web", ""), Is.Null);
        });
    }

    private static SdnPageDto SdnPage() => new()
    {
        Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test),
        Zones = [new SdnZoneDto { Name = "vlans", Type = "vlan", Bridge = "vmbr0" }, new SdnZoneDto { Name = "flat", Type = "simple", Dhcp = true },
                 new SdnZoneDto { Name = "flat2", Type = "simple", Dhcp = false }],
        Vnets = [new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20 }]
    };

    [Test]
    public void Effective_WhenZoneDoesNotServeDhcp_ShouldNotSendTheRange()
    {
        var range = new SdnNewVnetRequest { Vnet = "v1", Cidr = "10.0.0.0/24", DhcpStart = "10.0.0.10", DhcpEnd = "10.0.0.20" };

        Assert.Multiple(() =>
        {
            Assert.That(SdnRules.Effective(SdnPage(), range with { Zone = "vlans", Tag = 30 }), Has.Property("DhcpStart").Null.And.Property("DhcpEnd").Null);
            Assert.That(SdnRules.Effective(SdnPage(), range with { Zone = "flat2" }).DhcpStart, Is.Null, "zone simple sans DHCP");
            Assert.That(SdnRules.Effective(SdnPage(), range with { Zone = "flat", Tag = 5 }), Has.Property("DhcpStart").EqualTo("10.0.0.10").And.Property("Tag").Null);
        });
    }

    [Test]
    public void UserOf_WhenTheInterfaceAlreadyHoldsTheCard_ShouldNotCountTheVlanOfThatCard()
    {
        IReadOnlyList<NodeInterfaceDto> network =
        [
            new() { Name = "bond0", Type = "bond", Slaves = ["eth1"] }, new() { Name = "eth1", Type = "eth" },
            new() { Name = "vmbr1", Type = "bridge", BridgePorts = ["bond0"] }, new() { Name = "bond0.30", Type = "vlan", VlanId = 30, VlanRawDevice = "bond0" }
        ];

        Assert.Multiple(() =>
        {
            Assert.That(NodeNetworkEditRules.UserOf(network, "bond0", "vmbr1"), Is.Null, "la fenêtre de vmbr1 laisse bond0 cochée et libre");
            Assert.That(NodeNetworkEditRules.UserOf(network, "bond0", "vmbr9"), Is.Not.Null, "un autre pont ne la prend pas");
        });
    }
}
