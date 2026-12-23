using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Sensitive network actions through MCP: arguments read as text, omitted values kept as in the prefilled
///     dialog, object and value named in the arming request (an approval for one value never covers another).
/// </summary>
[TestFixture]
public sealed class InfraMcpRulesSReseauTests
{
    [Test]
    public void ArmingNames_WhenTheValueChangesOrIsLong_ShouldNameEachValueAndStayValid()
    {
        var link = InfraMcpRules.CorosyncEditName(1, InfraMcpRules.CorosyncAddresses(["pve2=10.0.0.2", "pve1 = 10.0.0.1"])!, 10, false);
        var picks = InfraMcpRules.AlignmentPicks(["pve2:vmbr1:vmbr0"])!;
        var long1 = InfraMcpRules.ArmingName(new string('a', 250) + " 1");
        var long2 = InfraMcpRules.ArmingName(new string('a', 250) + " 2");
        var zone = InfraMcpRules.SdnZoneName(new SdnZoneRequest { Name = "z1", Type = "vlan", Bridge = "vmbr0", Nodes = ["pve1", "pve2"] });

        Assert.Multiple(() =>
        {
            Assert.That(link, Is.EqualTo("link1 pve1=10.0.0.1 pve2=10.0.0.2 priority=10"));
            Assert.That(InfraMcpRules.CorosyncAddresses(["pve1=a", "pve1=b"]), Is.Null, "nœud en double");
            Assert.That(InfraMcpRules.CorosyncAddresses(["pve1"]), Is.Null, "entrée illisible");
            Assert.That(InfraMcpRules.AlignmentName(picks), Is.EqualTo("pve2:vmbr1→vmbr0"));
            Assert.That(InfraMcpRules.AlignmentPicks(["pve2:vmbr1"]), Is.Null);
            Assert.That(zone, Is.EqualTo("zone z1 type=vlan bridge=vmbr0 nodes=pve1+pve2"));
            Assert.That(long1, Is.Not.EqualTo(long2), "même début, valeurs différentes : deux noms");
            Assert.That(TokenArmingRules.IsObjectName(long1) && TokenArmingRules.IsObjectName(link) && TokenArmingRules.IsObjectName(zone), Is.True);
        });
    }

    [Test]
    public void Edits_WhenValuesAreOmittedOrEmpty_ShouldKeepThemOrRemoveThem()
    {
        var bridge = new NodeInterfaceDto { Name = "vmbr2", Type = "bridge", BridgePorts = ["eno2"], Cidr = "10.0.100.2/24", Gateway = "10.0.100.1", Mtu = 9000 };
        var iface = InfraMcpRules.NodeIface(bridge, NodeIfaceKind.Bridge, "vmbr2", null, null, true, null, "", null, null, null, null, null, false);
        var created = InfraMcpRules.NodeIface(null, NodeIfaceKind.Vlan, "eno1.40", null, null, null, null, null, null, null, null, "eno1", 40, false);
        var zone = new SdnZoneDto { Name = "z1", Type = "simple", Mtu = 1450, Dhcp = true, Ipam = "pve", Dns = "pdns" };
        var zoneEdit = InfraMcpRules.SdnZone(zone, "z1", null, null, null, null, null, null, null, null, "", null, null, null);
        var subnet = new SdnSubnetDto { Id = "z1-172.22.0.0-24", Vnet = "v1", Cidr = "172.22.0.0/24", Gateway = "172.22.0.1", Snat = true, DhcpRanges = [new("172.22.0.10", "172.22.0.50")] };
        var subnetEdit = InfraMcpRules.SdnSubnet(subnet, "10.9.0.0/24", null, null, null, "172.22.0.60");
        var vnet = InfraMcpRules.SdnVnet(new SdnVnetDto { Name = "v1", Zone = "z1", Tag = 40, Alias = "web" }, "v1", null, 0, null);

        Assert.Multiple(() =>
        {
            Assert.That(iface is { Create: false, Ports: ["eno2"], Cidr: "10.0.100.2/24", Gateway: null, Mtu: 9000, VlanAware: true }, Is.True,
                "omis : gardé ; vide : retiré");
            Assert.That(created is { Create: true, Kind: NodeIfaceKind.Vlan, RawDevice: "eno1", VlanId: 40 }, Is.True);
            Assert.That(zoneEdit is { Type: "simple", Mtu: 1450, Dhcp: true, Ipam: "pve", Dns: null }, Is.True);
            Assert.That(subnetEdit is { Cidr: "172.22.0.0/24", Gateway: "172.22.0.1", Snat: true, DhcpStart: "172.22.0.10", DhcpEnd: "172.22.0.60" }, Is.True,
                "réseau inchangé en modification");
            Assert.That(vnet is { Zone: "z1", Tag: null, Alias: "web" }, Is.True, "numéro 0 : retiré");
        });
    }
}
