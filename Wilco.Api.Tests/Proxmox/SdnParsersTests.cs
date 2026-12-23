using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     SDN page: reading the "pending=1" lists (format observed on PVE 9.2: state, pending, value "deleted"), the bridges and the state
///     of a node's zones, and the forms of the writes (creation, modification with "delete").
/// </summary>
[TestFixture]
public sealed class SdnParsersTests
{
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Vnets_WhenObjectsAreAppliedNewChangedOrDeleted_ShouldGiveTheValuesToApply", Vnets_WhenObjectsAreAppliedNewChangedOrDeleted_ShouldGiveTheValuesToApply),
            ("Subnets_WhenRangesAreStringsOrObjects_ShouldReadBoth", Subnets_WhenRangesAreStringsOrObjects_ShouldReadBoth),
            ("Node_WhenNetworkAndZonesAreRead_ShouldKeepBridgesAndZonesNotApplied", Node_WhenNetworkAndZonesAreRead_ShouldKeepBridgesAndZonesNotApplied),
            ("Zones_WhenPveListsVlanAndSimpleZones_ShouldReadBridgeMtuAndDhcp", Zones_WhenPveListsVlanAndSimpleZones_ShouldReadBridgeMtuAndDhcp),
            ("SubnetForm_WhenEditingASubnetWithSeveralRanges_ShouldKeepTheRangesNotShown", SubnetForm_WhenEditingASubnetWithSeveralRanges_ShouldKeepTheRangesNotShown),
            ("SubnetForm_WhenCreatingWithSnatAndRange_ShouldSendProxmoxFormat", SubnetForm_WhenCreatingWithSnatAndRange_ShouldSendProxmoxFormat),
            ("SubnetForm_WhenEditingASubnetOutsideASimpleZone_ShouldKeepSnatAndRanges", SubnetForm_WhenEditingASubnetOutsideASimpleZone_ShouldKeepSnatAndRanges),
            ("Vnets_WhenAKeyIsAddedWithoutState_ShouldStillCountAsChanged", Vnets_WhenAKeyIsAddedWithoutState_ShouldStillCountAsChanged),
            ("ZoneForm_WhenCreatingAVlanZone_ShouldSendNameTypeIpamAndBridge", ZoneForm_WhenCreatingAVlanZone_ShouldSendNameTypeIpamAndBridge),
            ("ZoneForm_WhenCreatingAQinqZoneOnTwoNodes_ShouldSendServiceTagProtocolAndNodes", ZoneForm_WhenCreatingAQinqZoneOnTwoNodes_ShouldSendServiceTagProtocolAndNodes),
            ("ZoneForm_WhenUpdatingWithoutNodesOrProtocol_ShouldDeleteThem", ZoneForm_WhenUpdatingWithoutNodesOrProtocol_ShouldDeleteThem),
            ("Zones_WhenQinqWithNodes_ShouldReadTagProtocolAndNodes", Zones_WhenQinqWithNodes_ShouldReadTagProtocolAndNodes),
            ("ZoneValidator_WhenQinqLacksItsServiceTag_ShouldRefuse", ZoneValidator_WhenQinqLacksItsServiceTag_ShouldRefuse),
            ("VnetForm_WhenUpdatingWithoutAlias_ShouldDeleteIt", VnetForm_WhenUpdatingWithoutAlias_ShouldDeleteIt),
            ("Subnets_WhenForcedDeleted_ShouldMarkEachAsDeleted", Subnets_WhenForcedDeleted_ShouldMarkEachAsDeleted),
            ("""CidrOf_WhenIdIsASubnetId_ShouldGiveItsNetwork ("zonevlan-10.0.140.0-24", "10.0.140.0/24")""", () => CidrOf_WhenIdIsASubnetId_ShouldGiveItsNetwork("zonevlan-10.0.140.0-24", "10.0.140.0/24")),
            ("""CidrOf_WhenIdIsASubnetId_ShouldGiveItsNetwork ("bad", null)""", () => CidrOf_WhenIdIsASubnetId_ShouldGiveItsNetwork("bad", null)));

        void Vnets_WhenObjectsAreAppliedNewChangedOrDeleted_ShouldGiveTheValuesToApply()
        {
            var vnets = SdnParsers.Vnets(Json("""
                [
                  {"alias":"140_SDN-demo","digest":null,"tag":140,"type":"vnet","vnet":"vnet140","zone":"zonevlan"},
                  {"type":"vnet","vnet":"vnet143","state":"new","pending":{"zone":"zonevlan","tag":143,"alias":"neuf"}},
                  {"alias":"ancien","tag":141,"type":"vnet","vnet":"vnet141","zone":"zonevlan","state":"changed","pending":{"alias":"deleted","tag":241}},
                  {"tag":142,"type":"vnet","vnet":"vnet142","zone":"zonevlan","state":"deleted"}
                ]
                """));

            Assert.That(vnets.Select(v => $"{v.Name}:{v.Tag}:{v.Alias}:{v.Change}"), Is.EqualTo(new[]
            {
                "vnet140:140:140_SDN-demo:None", "vnet141:241::Changed", "vnet142:142::Deleted", "vnet143:143:neuf:New"
            }));
        }

        void Subnets_WhenRangesAreStringsOrObjects_ShouldReadBoth()
        {
            var subnets = SdnParsers.Subnets("vnet140", Json("""
                [
                  {"cidr":"10.0.140.0/24","dhcp-range":[],"gateway":"10.0.140.254","subnet":"zonevlan-10.0.140.0-24","type":"subnet","vnet":"vnet140","zone":"zonevlan"},
                  {"subnet":"iso-10.9.0.0-24","type":"subnet","vnet":"vnet140","snat":1,"dhcp-range":["start-address=10.9.0.10,end-address=10.9.0.99"]},
                  {"subnet":"iso-10.8.0.0-24","type":"subnet","vnet":"vnet140","dhcp-range":[{"start-address":"10.8.0.5","end-address":"10.8.0.6"}]}
                ]
                """));

            Assert.That(subnets.Select(s => $"{s.Id}|{s.Cidr}|{s.Gateway}|{s.Snat}|{string.Join(',', s.DhcpRanges.Select(r => $"{r.Start}-{r.End}"))}"), Is.EqualTo(new[]
            {
                "zonevlan-10.0.140.0-24|10.0.140.0/24|10.0.140.254|False|", "iso-10.9.0.0-24|10.9.0.0/24||True|10.9.0.10-10.9.0.99",
                "iso-10.8.0.0-24|10.8.0.0/24||False|10.8.0.5-10.8.0.6"
            }));
        }

        void Node_WhenNetworkAndZonesAreRead_ShouldKeepBridgesAndZonesNotApplied()
        {
            var bridges = SdnParsers.Bridges(Json("""
                [{"iface":"eno1","type":"eth"},{"iface":"vmbr1","type":"bridge"},{"iface":"vmbr0","type":"bridge"},{"iface":"ovs0","type":"OVSBridge"},{"iface":"vmbr0.20","type":"vlan"}]
                """));
            var zones = SdnParsers.NodeZones(Json("""[{"status":"pending","zone":"zonevlan"},{"status":"available","zone":"vlans"},{"status":"error","zone":"vx"}]"""));

            var node = SdnParsers.Node("pve1", bridges, zones);

            Assert.Multiple(() =>
            {
                Assert.That(node.Bridges, Is.EqualTo(new[] { "ovs0", "vmbr0", "vmbr1" }));
                Assert.That(node.PendingZones, Is.EqualTo(new[] { "zonevlan" }));
                Assert.That(node.ErrorZones, Is.EqualTo(new[] { "vx" }));
            });
        }

        void Zones_WhenPveListsVlanAndSimpleZones_ShouldReadBridgeMtuAndDhcp()
        {
            var zones = SdnParsers.Zones(Json("""
                [
                  {"bridge":"vmbr0","digest":null,"ipam":"pve","type":"vlan","zone":"zonevlan"},
                  {"type":"simple","zone":"iso","state":"new","pending":{"ipam":"pve","dhcp":"dnsmasq","mtu":1450}}
                ]
                """));

            Assert.Multiple(() =>
            {
                Assert.That(zones[0], Is.EqualTo(new SdnZoneDto { Name = "iso", Type = "simple", Mtu = 1450, Dhcp = true, Ipam = "pve", Change = SdnChange.New }));
                Assert.That(zones[1], Is.EqualTo(new SdnZoneDto { Name = "zonevlan", Type = "vlan", Bridge = "vmbr0", Ipam = "pve" }));
            });
        }

        void SubnetForm_WhenEditingASubnetWithSeveralRanges_ShouldKeepTheRangesNotShown()
        {
            var existing = new SdnSubnetDto
            {
                Id = "iso-10.9.0.0-24", Vnet = "v1", Cidr = "10.9.0.0/24",
                DhcpRanges = [new SdnDhcpRange("10.9.0.10", "10.9.0.19"), new SdnDhcpRange("10.9.0.50", "10.9.0.59")]
            };

            var form = SdnParsers.SubnetForm(new SdnSubnetRequest { Cidr = "10.9.0.0/24", DhcpStart = "10.9.0.10", DhcpEnd = "10.9.0.29" }, existing, true);

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"), Is.EqualTo(new[]
            {
                "dhcp-range=start-address=10.9.0.10,end-address=10.9.0.29", "dhcp-range=start-address=10.9.0.50,end-address=10.9.0.59", "delete=gateway,snat"
            }));
        }

        void SubnetForm_WhenCreatingWithSnatAndRange_ShouldSendProxmoxFormat()
        {
            var form = SdnParsers.SubnetForm(new SdnSubnetRequest
            {
                Cidr = "10.9.0.0/24", Gateway = "10.9.0.1", Snat = true, DhcpStart = "10.9.0.10", DhcpEnd = "10.9.0.99"
            }, null, true);

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"), Is.EqualTo(new[]
            {
                "subnet=10.9.0.0/24", "type=subnet", "gateway=10.9.0.1", "snat=1", "dhcp-range=start-address=10.9.0.10,end-address=10.9.0.99"
            }));
        }

        void SubnetForm_WhenEditingASubnetOutsideASimpleZone_ShouldKeepSnatAndRanges()
        {
            var existing = new SdnSubnetDto
            {
                Id = "evpn-10.9.0.0-24", Vnet = "v1", Cidr = "10.9.0.0/24", Snat = true, DhcpRanges = [new SdnDhcpRange("10.9.0.10", "10.9.0.99")]
            };

            var form = SdnParsers.SubnetForm(new SdnSubnetRequest { Cidr = "10.9.0.0/24", Gateway = "10.9.0.254" }, existing, false);

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"), Is.EqualTo(new[] { "gateway=10.9.0.254" }));
        }

        void Vnets_WhenAKeyIsAddedWithoutState_ShouldStillCountAsChanged()
        {
            var vnets = SdnParsers.Vnets(Json("""[{"tag":20,"type":"vnet","vnet":"vnet20","zone":"vlans","pending":{"alias":"dmz"}}]"""));

            Assert.That(vnets.Single(), Is.EqualTo(new SdnVnetDto { Name = "vnet20", Zone = "vlans", Tag = 20, Alias = "dmz", Change = SdnChange.Changed }));
        }

        void ZoneForm_WhenCreatingAVlanZone_ShouldSendNameTypeIpamAndBridge()
        {
            var form = SdnParsers.ZoneForm(new SdnZoneRequest { Name = "vlans", Type = "vlan", Bridge = " vmbr0 " }, true, "vlan");

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"), Is.EqualTo(new[] { "zone=vlans", "type=vlan", "ipam=pve", "bridge=vmbr0" }));
        }

        void ZoneForm_WhenCreatingAQinqZoneOnTwoNodes_ShouldSendServiceTagProtocolAndNodes()
        {
            var form = SdnParsers.ZoneForm(new SdnZoneRequest
            {
                Name = "qq", Type = "qinq", Bridge = "vmbr1", Tag = 100, VlanProtocol = "802.1ad", Nodes = ["pve-2", "pve-1"]
            }, true, "qinq");

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"),
                Is.EqualTo(new[] { "zone=qq", "type=qinq", "ipam=pve", "bridge=vmbr1", "tag=100", "vlan-protocol=802.1ad", "nodes=pve-1,pve-2" }));
        }

        void ZoneForm_WhenUpdatingWithoutNodesOrProtocol_ShouldDeleteThem()
        {
            var form = SdnParsers.ZoneForm(new SdnZoneRequest { Name = "qq", Type = "qinq", Bridge = "vmbr1", Tag = 100, VlanProtocol = "802.1q" }, false, "qinq");

            Assert.That(form.Single(kv => kv.Key == "delete").Value!.Split(','), Is.SupersetOf(new[] { "vlan-protocol", "nodes" }));
        }

        void Zones_WhenQinqWithNodes_ShouldReadTagProtocolAndNodes()
        {
            var zone = SdnParsers.Zones(Json("""[{"zone":"qq","type":"qinq","bridge":"vmbr1","tag":100,"vlan-protocol":"802.1ad","nodes":"pve-1,pve-2"}]""")).Single();

            Assert.Multiple(() =>
            {
                Assert.That(zone.Tag, Is.EqualTo(100));
                Assert.That(zone.VlanProtocol, Is.EqualTo("802.1ad"));
                Assert.That(zone.Nodes, Is.EqualTo(new[] { "pve-1", "pve-2" }));
            });
        }

        void ZoneValidator_WhenQinqLacksItsServiceTag_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(global::Entities.Validation.SdnValidator.Zone(new SdnZoneRequest { Name = "qq", Type = "qinq", Bridge = "vmbr1" }, true), Is.EqualTo("VLAN : de 1 à 4094."));
                Assert.That(global::Entities.Validation.SdnValidator.Zone(new SdnZoneRequest { Name = "qq", Type = "qinq", Bridge = "vmbr1", Tag = 100 }, true), Is.Null);
                Assert.That(global::Entities.Validation.SdnValidator.Zone(
                    new SdnZoneRequest { Name = "qq", Type = "qinq", Bridge = "vmbr1", Tag = 100, VlanProtocol = "802.1x" }, true), Is.Not.Null);
            });

        void VnetForm_WhenUpdatingWithoutAlias_ShouldDeleteIt()
        {
            var form = SdnParsers.VnetForm(new SdnVnetRequest { Name = "vnet20", Zone = "vlans", Tag = 21 }, false);

            Assert.That(form.Select(kv => $"{kv.Key}={kv.Value}"), Is.EqualTo(new[] { "zone=vlans", "tag=21", "delete=alias" }));
        }

        void Subnets_WhenForcedDeleted_ShouldMarkEachAsDeleted() =>
            Assert.That(SdnParsers.Subnets("vnet140", Json("""[{"subnet":"iso-10.9.0.0-24","type":"subnet","vnet":"vnet140"}]"""), SdnChange.Deleted).Select(s => s.Change),
                Is.EqualTo(new[] { SdnChange.Deleted }));

        void CidrOf_WhenIdIsASubnetId_ShouldGiveItsNetwork(string id, string? cidr) => Assert.That(SdnParsers.CidrOf(id), Is.EqualTo(cidr));
    }
}
