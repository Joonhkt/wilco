using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network of a node edited from wilco: protected management chain, refusals, body sent to Proxmox, refusal to apply.</summary>
[TestFixture]
public sealed class NodeNetworkEditRulesTests
{
    /// <summary>Typical network: eno1+eno2 as bond0, vmbr0 (management 10.9.0.11) on bond0, VLAN vmbr0.20, vmbr1 on eno3, eno4 free.</summary>
    private static readonly IReadOnlyList<NodeInterfaceDto> _Network =
    [
        new() { Name = "eno1", Type = "eth" },
        new() { Name = "eno2", Type = "eth" },
        new() { Name = "eno3", Type = "eth" },
        new() { Name = "eno4", Type = "eth" },
        new() { Name = "bond0", Type = "bond", Slaves = ["eno1", "eno2"], BondMode = "802.3ad" },
        new() { Name = "vmbr0", Type = "bridge", BridgePorts = ["bond0"], Cidr = "10.9.0.11/24", Gateway = "10.9.0.1" },
        new() { Name = "vmbr0.20", Type = "vlan", Cidr = "10.20.0.11/24" },
        new() { Name = "vmbr1", Type = "bridge", BridgePorts = ["eno3"], Cidr = "10.99.0.11/24" }
    ];

    private static readonly IReadOnlySet<string> _Access = new HashSet<string> { "10.9.0.11" };

    private static (IReadOnlyList<string> Management, IReadOnlyList<string> Chain) Protected()
    {
        var management = NodeNetworkEditRules.Management(_Network, _Access);
        return (management, NodeNetworkEditRules.Chain(_Network, management));
    }

    private static IReadOnlyList<string> Refusals(NodeIfaceEditRequest request)
    {
        var (management, chain) = Protected();
        return NodeNetworkEditRules.EditRefusals(request, _Network, management, chain);
    }

    [Test]
    public void Chain_WhenBridgeOnBond_ShouldFollowPortsAndCards()
    {
        var (management, chain) = Protected();

        Assert.That(management, Is.EqualTo(new[] { "vmbr0" }));
        Assert.That(chain, Is.EquivalentTo(new[] { "vmbr0", "bond0", "eno1", "eno2" }));
    }

    [Test]
    public void Chain_WhenManagementIsAVlan_ShouldIncludeItsRawDevice()
    {
        var management = NodeNetworkEditRules.Management(_Network, new HashSet<string> { "10.20.0.11" });

        Assert.That(NodeNetworkEditRules.Chain(_Network, management), Is.EquivalentTo(new[] { "vmbr0.20", "vmbr0", "bond0", "eno1", "eno2" }));
    }

    [Test]
    public void EditRefusals_WhenNewBridgeOnFreeCard_ShouldAccept()
    {
        var request = new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr2", Ports = ["eno4"], Comment = "Stockage" };

        Assert.That(Refusals(request), Is.Empty);
    }

    [Test]
    public void EditRefusals_WhenPortAlreadyInABond_ShouldRefuseAndNameTheUser()
    {
        var request = new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr2", Ports = ["eno1"] };

        Assert.That(string.Join(" ", Refusals(request)), Does.Contain("eno1").And.Contain("bond0"));
    }

    [Test]
    public void EditRefusals_WhenManagementBridgeChangedWithoutConsole_ShouldRefuse()
    {
        var request = new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr0", Ports = ["bond0"], Cidr = "10.9.0.12/24", Gateway = "10.9.0.1" };

        Assert.That(Refusals(request), Has.Count.EqualTo(1));
        Assert.That(Refusals(request with { ConsoleAccess = true }), Is.Empty);
    }

    [Test]
    public void EditRefusals_WhenManagementAddressEmptied_ShouldRefuseEvenWithConsole()
    {
        var request = new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr0", Ports = ["bond0"], ConsoleAccess = true };

        Assert.That(Refusals(request), Is.EqualTo(new[] { "vmbr0 porte l'adresse de gestion : elle ne peut pas être vidée." }));
    }

    [Test]
    public void EditRefusals_WhenSecondGateway_ShouldRefuse()
    {
        var request = new NodeIfaceEditRequest
        {
            Create = true, Kind = NodeIfaceKind.Bridge, Name = "vmbr2", Ports = ["eno4"], Cidr = "10.50.0.11/24", Gateway = "10.50.0.1"
        };

        Assert.That(string.Join(" ", Refusals(request)), Does.Contain("vmbr0"));
    }

    [Test]
    public void EditRefusals_WhenGatewayOutsideNetwork_ShouldRefuse()
    {
        var request = new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr1", Ports = ["eno3"], Cidr = "10.99.0.11/24", Gateway = "10.98.0.1" };

        Assert.That(Refusals(request), Is.EqualTo(new[] { "La passerelle doit être dans le réseau de l'adresse." }));
    }

    [TestCase("vmbr0", 30, true)]
    [TestCase("vmbr0", 20, false)]
    [TestCase("vmbr9", 30, false)]
    [TestCase("vmbr0", 5000, false)]
    public void EditRefusals_WhenVlan_ShouldComputeNameAndCheckRawDevice(string raw, int id, bool accepted)
    {
        var request = new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Vlan, RawDevice = raw, VlanId = id, Cidr = "10.30.0.11/24" };

        Assert.That(NodeNetworkEditRules.NameOf(request), Is.EqualTo($"{raw}.{id}"));
        Assert.That(Refusals(request), accepted ? Is.Empty : Is.Not.Empty);
    }

    [Test]
    public void EditRefusals_WhenBondWithoutCardsOrHashOutsideLacp_ShouldRefuse()
    {
        Assert.That(Refusals(new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Bond, Name = "bond1", BondMode = "active-backup" }), Is.Not.Empty);
        Assert.That(Refusals(new NodeIfaceEditRequest
        {
            Create = true, Kind = NodeIfaceKind.Bond, Name = "bond1", BondMode = "active-backup", Ports = ["eno4"], HashPolicy = "layer2+3"
        }), Is.Not.Empty);
        Assert.That(Refusals(new NodeIfaceEditRequest
        {
            Create = true, Kind = NodeIfaceKind.Bond, Name = "bond1", BondMode = "802.3ad", Ports = ["eno4"], HashPolicy = "layer2+3"
        }), Is.Empty);
    }

    [TestCase("vmbr0")]
    [TestCase("bond0")]
    [TestCase("eno1")]
    public void DeleteRefusals_WhenManagementChain_ShouldRefuse(string name)
    {
        var (_, chain) = Protected();

        Assert.That(NodeNetworkEditRules.DeleteRefusals(name, _Network, chain, []),
            Is.EqualTo(new[] { name == "eno1" ? "eno1 est une carte physique : elle ne se retire pas." : $"{name} sert à la gestion : retrait refusé." }));
    }

    [Test]
    public void DeleteRefusals_WhenBridgeUsedByGuests_ShouldRefuseAndNameThem()
    {
        var (_, chain) = Protected();

        Assert.That(NodeNetworkEditRules.DeleteRefusals("vmbr1", _Network, chain, []), Is.Empty);
        Assert.That(string.Join(" ", NodeNetworkEditRules.DeleteRefusals("vmbr1", _Network, chain, ["101 web"])), Does.Contain("101 web"));
    }

    [Test]
    public void DeleteRefusals_WhenPhysicalCard_ShouldRefuse()
    {
        var (_, chain) = Protected();

        Assert.That(NodeNetworkEditRules.DeleteRefusals("eno4", _Network, chain, []), Is.EqualTo(new[] { "eno4 est une carte physique : elle ne se retire pas." }));
    }

    [Test]
    public void Form_WhenUpdateClearsAddress_ShouldSendTypeAndDeleteList()
    {
        var form = NodeNetworkEditRules.Form(new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bridge, Name = "vmbr1", Ports = ["eno3"] });

        Assert.That(form[0], Is.EqualTo(new KeyValuePair<string, string?>("type", "bridge")));
        Assert.That(form.Any(kv => kv.Key == "iface"), Is.False);
        Assert.That(form.Single(kv => kv.Key == "delete").Value, Is.EqualTo("bridge_vlan_aware,cidr,gateway,mtu,comments"));
    }

    [TestCase("active-backup", "eno4", "bond-primary=eno4")]
    [TestCase("active-backup", "eno5", "delete=bond_xmit_hash_policy,bond-primary,gateway,mtu,comments")]
    [TestCase("802.3ad", "eno4", "delete=bond_xmit_hash_policy,bond-primary,gateway,mtu,comments")]
    public void Form_WhenBondHasAPreferredMember_ShouldKeepItOnlyWhileItFits(string mode, string second, string expected)
    {
        var current = new NodeInterfaceDto { Name = "bond0", Type = "bond", BondMode = "active-backup", BondPrimary = "eno4", Slaves = ["eno3", "eno4"], Cidr6 = "2001:db8::2/64" };

        var form = NodeNetworkEditRules.Form(new NodeIfaceEditRequest { Kind = NodeIfaceKind.Bond, Name = "bond0", Ports = ["eno3", second], BondMode = mode, Cidr = "192.0.2.2/24" }, current)
            .Select(kv => $"{kv.Key}={kv.Value}").ToList();

        Assert.That(form, Does.Contain(expected).And.Contain("cidr6=2001:db8::2/64"));
    }

    [Test]
    public void Form_WhenCreateVlan_ShouldSendNameRawDeviceAndId()
    {
        var form = NodeNetworkEditRules.Form(new NodeIfaceEditRequest { Create = true, Kind = NodeIfaceKind.Vlan, RawDevice = "vmbr0", VlanId = 30, Cidr = "10.30.0.11/24" })
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        Assert.That(form["iface"], Is.EqualTo("vmbr0.30"));
        Assert.That(form["vlan-raw-device"], Is.EqualTo("vmbr0"));
        Assert.That(form["vlan-id"], Is.EqualTo("30"));
        Assert.That(form.ContainsKey("delete"), Is.False);
    }

    [Test]
    public void ApplyRefusals_WhenNoKeyOrOldScriptOrOtherNode_ShouldRefuse()
    {
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", true, true, NodeSshRules.NetGuardSince, null, null), Is.Empty);
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", false, true, NodeSshRules.NetGuardSince, null, null), Is.Not.Empty);
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", true, false, NodeSshRules.NetGuardSince, null, null), Is.Not.Empty);
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", true, true, NodeSshRules.NetGuardSince - 1, null, null), Is.Not.Empty);
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", true, true, NodeSshRules.NetGuardSince, null, "pve2"), Is.Not.Empty);
        Assert.That(NodeNetworkEditRules.ApplyRefusals("pve1", true, true, NodeSshRules.NetGuardSince, new NodeNetworkGuardDto(), null), Is.Not.Empty);
    }

    [TestCase(90, "01:30")]
    [TestCase(5, "00:05")]
    public void Countdown_WhenSeconds_ShouldShowMinutesAndSeconds(int seconds, string expected) =>
        Assert.That(NodeNetworkEditRules.Countdown(seconds), Is.EqualTo(expected));
}
