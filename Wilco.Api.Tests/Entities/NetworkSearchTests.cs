using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Search of the Network report: by name, IP, number, network or bridge, and networks that contain an address.</summary>
[TestFixture]
public sealed class NetworkSearchTests
{
    private static readonly NetworkReportDto _Report = new()
    {
        Sites =
        [
            new NetworkSiteDto
            {
                Id = "paris", Name = "Paris",
                Segments = [new NetworkSegmentDto { Title = "Paris", Main = true, Network = "172.21.3.0/24", Interface = "vmbr0", Gateway = "172.21.3.1", Hosts = ["pve-01"] }]
            },
            new NetworkSiteDto { Id = "lyon", Name = "Lyon" }
        ],
        Hosts =
        [
            new NetworkHostDto { Name = "pve-01", Kind = NetworkHostKind.Node, DatacenterId = "paris", DatacenterName = "Paris", Ip = "172.21.3.11", Network = "172.21.3.0/24", Interface = "vmbr0", Gateway = "172.21.3.1" },
            new NetworkHostDto { Name = "pve-lyon-01", Kind = NetworkHostKind.Node, DatacenterId = "lyon", DatacenterName = "Lyon", Ip = "10.30.0.11" }
        ],
        Vlans =
        [
            new NetworkVlanDto
            {
                DatacenterId = "paris", Tag = 82, Bridge = "vdmz", Name = "dmz", Color = "#000000", Network = "172.21.82.0/24", Gateway = "172.21.82.1",
                Bridges = ["vdmz → vmbr0"], Firewall = "",
                Guests =
                [
                    new NetworkGuestDto { VmId = 160, Name = "web-01", Node = "pve-01", Ip = "172.21.82.30", Detail = "prod · app" },
                    new NetworkGuestDto { VmId = 161, Type = GuestType.Lxc, Name = "Réplica-web", Node = "pve-02", Ip = "172.21.82.31" }
                ]
            },
            new NetworkVlanDto
            {
                DatacenterId = "lyon", Tag = 20, Name = "VLAN 20", Color = "#000000", Firewall = "",
                Guests = [new NetworkGuestDto { VmId = 300, Name = "web-lyon", Node = "pve-lyon-01", Ip = "10.30.20.5" }]
            }
        ],
        Devices = [new NetworkDeviceDto { Id = "d1", Name = "fw-paris", Ip = "172.21.3.1", Role = NetworkDeviceRole.Firewall, Description = "FortiGate 60F" }],
        Gateways = [new NetworkGatewayDto { Ip = "10.30.0.254", Kind = NetworkGatewayKind.Unknown, DatacenterIds = ["lyon"], Hosts = ["pve-lyon-01"] }],
        Tunnels =
        [
            new NetworkTunnelDto
            {
                Record = new NetworkTunnelRecordDto { Id = "t1", Name = "Paris ⇄ Metz", EndpointA = "172.21.3.1", EndpointB = "10.40.8.254", NetworksA = ["172.21.3.0/24"], NetworksB = ["10.40.8.0/24"] },
                EndpointALabel = "fw-paris (172.21.3.1)", EndpointBLabel = "10.40.8.254", DatacenterA = "paris"
            }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Find_ShouldPutTheExactAddressFirst", Find_ShouldPutTheExactAddressFirst),
            ("Find_WithADatacenter_ShouldKeepItsResultsAndTheDevices", Find_WithADatacenter_ShouldKeepItsResultsAndTheDevices),
            ("Find_ShouldRequireEveryWord", Find_ShouldRequireEveryWord),
            ("Find_ShouldFindVlansByNumberBridgeOrGateway", Find_ShouldFindVlansByNumberBridgeOrGateway),
            ("Find_WhenTheQueryIsAnAddress_ShouldAlsoFindTheNetworksThatContainIt", Find_WhenTheQueryIsAnAddress_ShouldAlsoFindTheNetworksThatContainIt),
            ("Find_ShouldFindUnknownGatewaysAndDevicesByDescription", Find_ShouldFindUnknownGatewaysAndDevicesByDescription),
            ("Find_ShouldFindAVmByItsNameIgnoringCaseAndAccents", Find_ShouldFindAVmByItsNameIgnoringCaseAndAccents),
            ("""Find_WhenTheQueryIsEmpty_ShouldFindNothing ("")""", () => Find_WhenTheQueryIsEmpty_ShouldFindNothing("")),
            ("""Find_WhenTheQueryIsEmpty_ShouldFindNothing ("   ")""", () => Find_WhenTheQueryIsEmpty_ShouldFindNothing("   ")),
            ("Find_WhenTheQueryIsEmpty_ShouldFindNothing (null)", () => Find_WhenTheQueryIsEmpty_ShouldFindNothing(null)));

        void Find_ShouldPutTheExactAddressFirst()
        {
            var hits = NetworkSearch.Find(_Report, "172.21.3.1");

            Assert.Multiple(() =>
            {
                Assert.That(hits[0] is { Kind: NetworkSearchKind.Device, Name: "fw-paris" }, Is.True, "adresse égale");
                Assert.That(hits.Select(h => h.Name), Does.Contain("pve-01"), "commence par elle (172.21.3.11), ou la passerelle");
                Assert.That(hits.Single(h => h.Kind == NetworkSearchKind.Tunnel).Contains, Is.False, "extrémité du tunnel : trouvé par le texte");
            });
        }

        void Find_WithADatacenter_ShouldKeepItsResultsAndTheDevices()
        {
            var hits = NetworkSearch.Find(_Report, "web", "lyon");
            var devices = NetworkSearch.Find(_Report, "fw-paris", "lyon");

            Assert.Multiple(() =>
            {
                Assert.That(hits.Select(h => h.Name), Is.EqualTo(new[] { "web-lyon" }));
                Assert.That(devices.Select(h => h.Kind), Is.EqualTo(new[] { NetworkSearchKind.Device }), "un appareil n'a pas de datacenter");
            });
        }

        void Find_ShouldRequireEveryWord()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkSearch.Find(_Report, "web prod").Select(h => h.Name), Is.EqualTo(new[] { "web-01" }), "nom et étiquette");
                Assert.That(NetworkSearch.Find(_Report, "web paris").Select(h => h.Name), Is.EqualTo(new[] { "Réplica-web", "web-01" }), "nom du datacenter");
                Assert.That(NetworkSearch.Find(_Report, "vm 300").Single().VmId, Is.EqualTo(300));
            });
        }

        void Find_ShouldFindVlansByNumberBridgeOrGateway()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkSearch.Find(_Report, "vlan 20").Where(h => h.Kind == NetworkSearchKind.Vlan).Select(h => h.Name), Is.EqualTo(new[] { "VLAN 20" }));
                Assert.That(NetworkSearch.Find(_Report, "vdmz").Where(h => h.Kind == NetworkSearchKind.Vlan).Select(h => h.Name), Is.EqualTo(new[] { "dmz (VLAN 82)" }));
                Assert.That(NetworkSearch.Find(_Report, "172.21.82.1").Single(h => h.Kind == NetworkSearchKind.Vlan).Contains, Is.False, "sa passerelle : trouvé par le texte");
            });
        }

        void Find_WhenTheQueryIsAnAddress_ShouldAlsoFindTheNetworksThatContainIt()
        {
            var hits = NetworkSearch.Find(_Report, "172.21.82.200");

            var vlan = hits.Single();
            Assert.That(vlan is { Kind: NetworkSearchKind.Vlan, Name: "dmz (VLAN 82)", Contains: true, Zone: "paris/82/vdmz" }, Is.True);
            Assert.That(NetworkSearch.Find(_Report, "10.40.8.7").Single() is { Kind: NetworkSearchKind.Tunnel, Contains: true }, Is.True, "réseau d'un tunnel");
            Assert.That(NetworkSearch.Find(_Report, "172.21.3.99").Select(h => h.Kind), Is.EquivalentTo(new[] { NetworkSearchKind.Network, NetworkSearchKind.Tunnel }));
        }

        void Find_ShouldFindUnknownGatewaysAndDevicesByDescription()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkSearch.Find(_Report, "10.30.0.254").Single() is { Kind: NetworkSearchKind.Gateway, DatacenterId: "lyon" }, Is.True);
                Assert.That(NetworkSearch.Find(_Report, "fortigate").Single().Name, Is.EqualTo("fw-paris"));
            });
        }

        void Find_ShouldFindAVmByItsNameIgnoringCaseAndAccents()
        {
            var hit = NetworkSearch.Find(_Report, "replica").Single();

            Assert.That(hit is { Kind: NetworkSearchKind.Guest, VmId: 161, GuestType: GuestType.Lxc, DatacenterId: "paris", Zone: "paris/82/vdmz", Ip: "172.21.82.31" }, Is.True);
            Assert.That(hit.Where, Is.EqualTo("Paris · dmz (VLAN 82) · vdmz → vmbr0 · CT 161 sur pve-02"));
        }

        void Find_WhenTheQueryIsEmpty_ShouldFindNothing(string? query) =>
            Assert.That(NetworkSearch.Find(_Report, query), Is.Empty);
    }
}
