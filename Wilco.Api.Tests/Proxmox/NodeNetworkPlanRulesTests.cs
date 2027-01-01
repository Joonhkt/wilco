using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Network of the new host copied from the model host: bond, bridges, VLANs and their address, jumbo frames, nothing for what is already right.</summary>
[TestFixture]
public sealed class NodeNetworkPlanRulesTests
{
    private static IReadOnlyList<PlanIface> Read(string json) => NodeNetworkPlanRules.Read(JsonDocument.Parse(json).RootElement);

    /// <summary>Model host (pve1, 10.0.100.11): bond0 LACP on eno1 + eno2, vlan-aware vmbr0 on it, vmbr0.20, vmbr1 in 9000 on eno3.</summary>
    private static readonly IReadOnlyList<PlanIface> _Member = Read("""
        [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth","mtu":9000},{"iface":"eno4","type":"eth"},
         {"iface":"bond0","type":"bond","slaves":"eno1 eno2","bond_mode":"802.3ad","bond_xmit_hash_policy":"layer3+4"},
         {"iface":"vmbr0","type":"bridge","bridge_ports":"bond0","cidr":"10.0.100.11/24","gateway":"10.0.100.1","bridge_vlan_aware":1,"bridge_vids":"2-4094"},
         {"iface":"vmbr0.20","type":"vlan","cidr":"10.0.120.11/24"},
         {"iface":"vmbr0.40","type":"vlan","cidr":"10.0.140.11/24"},
         {"iface":"vmbr1","type":"bridge","bridge_ports":"eno3","cidr":"10.0.199.11/24","mtu":9000,"comments":"Ceph et migrations\n"}]
        """);

    /// <summary>Freshly installed new host, cards already named like the others: vmbr0 on eno1.</summary>
    private static readonly IReadOnlyList<PlanIface> _Fresh = Read("""
        [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth"},{"iface":"eno4","type":"eth"},
         {"iface":"vmbr0","type":"bridge","bridge_ports":"eno1","cidr":"10.0.100.14/24","gateway":"10.0.100.1"}]
        """);

    private static NetworkPlan Plan(IReadOnlyList<PlanIface> host, NodeBondMode? mode = null, IReadOnlyCollection<string>? vlans = null, bool? jumbo = null) =>
        NodeNetworkPlanRules.Plan(_Member, host, "10.0.100.14", "pve4", mode, vlans, jumbo, ["10.0.140.11"]);

    private static string Line(NetPlanLine line) =>
        $"{(line.Create ? "create" : "update")} {line.Iface} {string.Join(' ', line.Values.Select(v => $"{v.Key}={v.Value}"))}";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_OnAFreshHost_ShouldCopyTheModelKeepingTheHostAddress", Plan_OnAFreshHost_ShouldCopyTheModelKeepingTheHostAddress),
            ("Plan_WithActiveBackupNoJumboAndOneVlan_ShouldFollowTheChoices", Plan_WithActiveBackupNoJumboAndOneVlan_ShouldFollowTheChoices),
            ("Plan_WhenTheHostIsAlreadyLikeTheModel_ShouldChangeNothing", Plan_WhenTheHostIsAlreadyLikeTheModel_ShouldChangeNothing),
            ("Plan_WhenTheBondCardsAreMissing_ShouldBlockAndSayToRenameThem", Plan_WhenTheBondCardsAreMissing_ShouldBlockAndSayToRenameThem),
            ("""DeriveCidr_ShouldTakeTheEndOfTheHostAddress ("10.0.130.11/24", "10.0.100.14", "10.0.130.14/24")""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.130.11/24", "10.0.100.14", "10.0.130.14/24")),
            ("""DeriveCidr_ShouldTakeTheEndOfTheHostAddress ("192.168.5.201/16", "10.0.100.7", "192.168.5.7/16")""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("192.168.5.201/16", "10.0.100.7", "192.168.5.7/16")),
            ("""DeriveCidr_ShouldTakeTheEndOfTheHostAddress ("fd00::11/64", "10.0.100.14", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("fd00::11/64", "10.0.100.14", null)),
            ("""DeriveCidr_ShouldTakeTheEndOfTheHostAddress ("10.0.130.11/32", "10.0.100.14", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.130.11/32", "10.0.100.14", null)),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.99.2/29", "10.0.0.14", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.99.2/29", "10.0.0.14", null)),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.99.2/29", "10.0.0.3", "10.0.99.3/29")""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.99.2/29", "10.0.0.3", "10.0.99.3/29")),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.30.130/25", "10.0.0.14", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.30.130/25", "10.0.0.14", null)),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.30.130/25", "10.0.0.140", "10.0.30.140/25")""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.30.130/25", "10.0.0.140", "10.0.30.140/25")),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.99.2/29", "10.0.0.7", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.99.2/29", "10.0.0.7", null)),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.99.2/24", "10.0.0.14", "10.0.99.14/24")""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.99.2/24", "10.0.0.14", "10.0.99.14/24")),
            ("""DeriveCidr_WhenThePrefixIsLongerThan24_ShouldStayInsideTheNetworkOrGiveNothing ("10.0.99.2/24", "10.0.0.255", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress("10.0.99.2/24", "10.0.0.255", null)),
            ("""DeriveCidr_ShouldTakeTheEndOfTheHostAddress (null, "10.0.100.14", null)""", () => DeriveCidr_ShouldTakeTheEndOfTheHostAddress(null, "10.0.100.14", null)),
            ("Plan_WhenTheModelHostHasNoInterface_ShouldNotThrow", Plan_WhenTheModelHostHasNoInterface_ShouldNotThrow));

        void Plan_OnAFreshHost_ShouldCopyTheModelKeepingTheHostAddress()
        {
            var plan = Plan(_Fresh);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Blocked, Is.Null);
                Assert.That((plan.Bond, plan.Mode, plan.JumboMtu, plan.Jumbo), Is.EqualTo(("bond0", NodeBondMode.Lacp, 9000, true)));
                Assert.That(plan.Lines.Select(Line), Is.EqualTo(new[]
                {
                    "update eno3 type=eth mtu=9000",
                    "update vmbr0 type=bridge delete=bridge_ports",
                    "create bond0 type=bond slaves=eno1 eno2 bond_mode=802.3ad bond_xmit_hash_policy=layer3+4 autostart=1",
                    "update vmbr0 type=bridge bridge_ports=bond0 bridge_vlan_aware=1 bridge_vids=2-4094",
                    "create vmbr1 type=bridge bridge_ports=eno3 mtu=9000 cidr=10.0.199.14/24 autostart=1",
                    "create vmbr0.20 type=vlan cidr=10.0.120.14/24 autostart=1",
                    "create vmbr0.40 type=vlan cidr=10.0.140.14/24 autostart=1"
                }));
                Assert.That(plan.Lines.SelectMany(l => l.Values).Where(v => v.Key == "gateway"), Is.Empty, "passerelle de l'hôte gardée");
                Assert.That(plan.Changes, Has.Count.EqualTo(6), "une phrase par interface changée (libérer eno1 n'en est pas une)");
                Assert.That(plan.Vlans.Select(v => (v.Id, v.Label, v.Cidr)), Is.EqualTo(new[] { (20, "10.0.120.0/24", (string?)"10.0.120.14/24"), (40, "Corosync", "10.0.140.14/24") }));
                Assert.That(NodeSshRules.NetPlanInput(plan.Lines), Is.Not.Null, "toutes les lignes passent le contrôle du script");
            });
        }

        void Plan_WithActiveBackupNoJumboAndOneVlan_ShouldFollowTheChoices()
        {
            var plan = Plan(_Fresh, NodeBondMode.ActiveBackup, ["vmbr0.40"], jumbo: false);
            var lines = plan.Lines.Select(Line).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Some.EqualTo("create bond0 type=bond slaves=eno1 eno2 bond_mode=active-backup bond-primary=eno1 autostart=1"));
                Assert.That(lines, Has.None.Contains("mtu="), "grandes trames laissées");
                Assert.That(lines, Has.None.Contains("vmbr0.20"));
                Assert.That(plan.Vlans.Single(v => v.Iface == "vmbr0.20").Selected, Is.False);
            });
        }

        void Plan_WhenTheHostIsAlreadyLikeTheModel_ShouldChangeNothing()
        {
            var already = Read("""
                [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth","mtu":9000},
                 {"iface":"bond0","type":"bond","slaves":"eno2 eno1","bond_mode":"802.3ad","bond_xmit_hash_policy":"layer3+4"},
                 {"iface":"vmbr0","type":"bridge","bridge_ports":"bond0","cidr":"10.0.100.14/24","bridge_vlan_aware":1,"bridge_vids":"2-4094"},
                 {"iface":"vmbr0.20","type":"vlan","cidr":"10.0.120.14/24"},{"iface":"vmbr0.40","type":"vlan","cidr":"10.0.140.14/24"},
                 {"iface":"vmbr1","type":"bridge","bridge_ports":"eno3","cidr":"10.0.199.14/24","mtu":9000}]
                """);

            Assert.That(Plan(already).Lines, Is.Empty);
        }

        void Plan_WhenTheBondCardsAreMissing_ShouldBlockAndSayToRenameThem()
        {
            var plan = Plan(Read("""[{"iface":"enp1s0f0","type":"eth"},{"iface":"vmbr0","type":"bridge","bridge_ports":"enp1s0f0","cidr":"10.0.100.14/24"}]"""));

            Assert.Multiple(() =>
            {
                Assert.That(plan.Blocked, Does.Contain("eno1\neno2\neno3"));
                Assert.That(plan.Lines, Is.Empty);
            });
        }

        void DeriveCidr_ShouldTakeTheEndOfTheHostAddress(string? member, string host, string? expected) =>
            Assert.That(NodeNetworkPlanRules.DeriveCidr(member, host), Is.EqualTo(expected));

        void Plan_WhenTheModelHostHasNoInterface_ShouldNotThrow() =>
            Assert.DoesNotThrow(() => NodeNetworkPlanRules.Plan([], _Fresh, "10.0.100.14", "pve4", null, null, null, []));
    }

    [Test]
    public void Plan_WhenVlanNameHasNoDot_ShouldKeepRawDeviceAndId()
    {
        var member = Read("""
            [{"iface":"eno1","type":"eth"},{"iface":"bond0","type":"bond","slaves":"eno1","bond_mode":"802.3ad"},
             {"iface":"vlan40","type":"vlan","vlan-raw-device":"bond0","vlan-id":40,"cidr":"10.0.140.11/24"},
             {"iface":"bond0.50","type":"vlan","cidr":"10.0.150.11/24"}]
            """);
        var host = Read("""[{"iface":"eno1","type":"eth"},{"iface":"vmbr0","type":"bridge","bridge_ports":"eno1","cidr":"10.0.100.14/24"}]""");

        var plan = NodeNetworkPlanRules.Plan(member, host, "10.0.100.14", "pve4", null, null, null, []);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Lines.Select(Line), Does.Contain("create vlan40 type=vlan vlan-raw-device=bond0 vlan-id=40 cidr=10.0.140.14/24 autostart=1"));
            Assert.That(plan.Lines.Select(Line), Does.Contain("create bond0.50 type=vlan cidr=10.0.150.14/24 autostart=1"));
            Assert.That(NodeSshRules.NetPlanInput(plan.Lines), Is.Not.Null, "toutes les lignes passent le contrôle du script");
        });
    }

    [Test]
    public void Plan_WhenABridgeToChangeHasAFixedIpv6Address_ShouldSendItAgain()
    {
        var host = Read("""
            [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth"},
             {"iface":"vmbr0","type":"bridge","bridge_ports":"eno1","cidr":"10.0.100.14/24","cidr6":"fd00::14/64","gateway6":"fd00::1"}]
            """);

        var plan = Plan(host);

        Assert.That(plan.Blocked, Is.Null);
        Assert.That(plan.Lines.Select(Line).Where(l => l.StartsWith("update vmbr0 ", StringComparison.Ordinal)), Is.Not.Empty.And.All.EndsWith("cidr=10.0.100.14/24 cidr6=fd00::14/64"));
        Assert.That(NodeSshRules.NetPlanInput(plan.Lines), Does.Contain("cidr6=fd00::14/64"));
    }

    [TestCase(""" "method6":"auto" """)]
    [TestCase(""" "method6":"dhcp" """)]
    public void Plan_WhenABridgeToChangeHasAnAutomaticIpv6Address_ShouldSendNothingAndNameIt(string address)
    {
        var host = Read($$"""
            [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth"},
             {"iface":"vmbr0","type":"bridge","bridge_ports":"eno1","cidr":"10.0.100.14/24",{{address}}}]
            """);

        var plan = Plan(host);

        Assert.That(plan.Lines, Is.Empty);
        Assert.That(plan.Blocked, Does.Contain("vmbr0").And.Contain("IPv6").And.Contain("pve4"));
    }

    [Test]
    public void Plan_WhenTheIpv6AddressIsOnAnUntouchedInterface_ShouldNotBlock()
    {
        var host = Read("""
            [{"iface":"eno1","type":"eth"},{"iface":"eno2","type":"eth"},{"iface":"eno3","type":"eth"},
             {"iface":"vmbr0","type":"bridge","bridge_ports":"eno1","cidr":"10.0.100.14/24"},{"iface":"vmbr9","type":"bridge","cidr6":"fd00::14/64"}]
            """);

        Assert.That(Plan(host).Blocked, Is.Null);
    }
}
