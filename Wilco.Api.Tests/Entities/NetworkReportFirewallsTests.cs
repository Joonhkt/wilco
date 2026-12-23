using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Network report, tunnels read on the firewalls and through UniFi: Paris goes out through a UniFi gateway (172.21.3.1), Lyon through fw-lyon
///     (pfSense, 10.30.0.1), Metz through fw-metz (strongSwan, 10.40.8.254). Matching with the declared tunnels, undeclared tunnels read, UniFi.
/// </summary>
[TestFixture]
public sealed class NetworkReportFirewallsTests
{
    private static NetworkHostFacts Node(string name, string cidr, string gateway) => new()
    {
        Name = name, Kind = NetworkHostKind.Node, ManagementIp = cidr.Split('/')[0],
        Interfaces = [new NodeInterfaceDto { Name = "vmbr0", Type = "bridge", Active = true, Cidr = cidr, Gateway = gateway }]
    };

    private static readonly NetworkDatacenterFacts[] _Datacenters =
    [
        new() { Id = "paris", Name = "Paris", Nodes = [Node("pve-01", "172.21.3.11/24", "172.21.3.1"), Node("pve-02", "172.21.3.12/24", "172.21.3.1")] },
        new() { Id = "lyon", Name = "Lyon", Nodes = [Node("lyon-01", "10.30.0.11/24", "10.30.0.1")] },
        new() { Id = "metz", Name = "Metz", Nodes = [Node("metz-01", "10.40.8.11/24", "10.40.8.254")] }
    ];

    private static TunnelReading Tunnel(string name, TunnelState state, string local, string remote, string? remoteAddress = null, long? bytesIn = null) => new()
    {
        Name = name, State = state, RemoteAddress = remoteAddress, BytesIn = bytesIn,
        Children = [new TunnelChildReading { LocalNetworks = [local], RemoteNetworks = [remote], State = state }]
    };

    private static NetworkFirewallDto Firewall(string id, string name, string gateway, FirewallKind kind) => new()
    {
        Id = id, Name = name, GatewayIp = gateway, Kind = kind, Mode = kind == FirewallKind.StrongSwan ? FirewallAccessMode.Ssh : FirewallAccessMode.Api,
        Address = kind == FirewallKind.StrongSwan ? "fw-metz.example.net" : $"https://{gateway}"
    };

    private static readonly NetworkFirewallDto _FwLyon = Firewall("fw1", "fw-lyon", "10.30.0.1", FirewallKind.PfSense);
    private static readonly NetworkFirewallDto _FwMetz = Firewall("fw2", "fw-metz", "10.40.8.254", FirewallKind.StrongSwan);

    private static readonly FirewallReadingDto _LyonReading = new()
    {
        FirewallId = "fw1", Method = "API REST pfSense",
        Tunnels =
        [
            Tunnel("con1", TunnelState.Up, "10.30.0.0/24", "172.21.3.0/24", bytesIn: 4096) with { Description = "Paris" },
            Tunnel("con2", TunnelState.Down, "10.30.0.0/24", "10.40.8.0/24") with { Description = "Metz" },
            Tunnel("con3", TunnelState.Up, "10.30.0.0/24", "192.168.10.0/24") with { Description = "Bureau Nantes" }
        ]
    };

    private static readonly FirewallReadingDto _MetzReading = new()
    {
        FirewallId = "fw2", Method = "swanctl --list-sas (SSH)", Tunnels = [Tunnel("metz-lyon", TunnelState.Down, "10.40.8.0/24", "10.30.0.0/24")]
    };

    private static readonly NetworkUnifiControllerDto _Controller = new() { Id = "u1", Name = "Paris", Url = "https://172.21.3.1", Site = "default", HasApiKey = true };

    private static readonly UnifiReadingDto _Unifi = new()
    {
        ControllerId = "u1",
        Devices =
        [
            new UnifiDeviceReading { Id = "d1", Name = "udm-paris", Model = "UDM Pro", Kind = UnifiDeviceKind.Gateway, Ip = "172.21.3.1", Online = true, Version = "4.1.13" },
            new UnifiDeviceReading { Id = "d2", Name = "usw-paris", Model = "USW Pro 24", Kind = UnifiDeviceKind.Switch, Ip = "172.21.3.2", Mac = "74:ac:b9:00:00:02", Online = true }
        ],
        Clients =
        [
            new UnifiClientReading { Mac = "bc:24:11:00:00:11", Ip = "172.21.3.11", UplinkDeviceId = "d2", Port = 3 },
            new UnifiClientReading { Mac = "bc:24:11:00:00:12", Ip = "172.21.3.12", Wired = false, UplinkDeviceId = "d2" }
        ],
        Networks = [new UnifiNetworkReading("LAN", "172.21.3.1/24", null)],
        Vpns = [new TunnelReading { Name = "Paris ⇄ Lyon", State = TunnelState.Up, Children = [new TunnelChildReading { RemoteNetworks = ["10.30.0.0/24"], State = TunnelState.Up }] }]
    };

    private static NetworkTunnelRecordDto Declared(string id, string name, string a, string netA, string b, string netB) => new()
    {
        Id = id, Name = name, EndpointA = a, EndpointB = b, NetworksA = [netA], NetworksB = [netB]
    };

    private static NetworkReportDto Report(IReadOnlyList<FirewallReadingDto>? readings = null) => NetworkReport.Build(new NetworkReportInput
    {
        Datacenters = _Datacenters,
        Tunnels =
        [
            Declared("t1", "Paris ⇄ Lyon", "172.21.3.1", "172.21.3.0/24", "10.30.0.1", "10.30.0.0/24"),
            Declared("t2", "Lyon ⇄ Lille", "fw-lyon", "10.30.0.0/24", "203.0.113.90", "172.20.0.0/24"),
            Declared("t3", "Externe", "5.6.7.8", "172.30.0.0/24", "9.9.9.9", "172.31.0.0/24")
        ],
        Firewalls = [_FwLyon, _FwMetz],
        FirewallReadings = readings ?? [_LyonReading, _MetzReading],
        UnifiControllers = [_Controller],
        UnifiReadings = [_Unifi]
    });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WithAUnifiController_ShouldNameTheGatewayAndGiveEachHostItsPort", Build_WithAUnifiController_ShouldNameTheGatewayAndGiveEachHostItsPort),
            ("Build_WhenTunnelsAreReadButNotDeclared_ShouldShowThemOnceEvenIfSeenOnBothEnds", Build_WhenTunnelsAreReadButNotDeclared_ShouldShowThemOnceEvenIfSeenOnBothEnds),
            ("Build_WhenADeclaredTunnelIsSeenOnBothEnds_ShouldSayItIsUpAndWhereFrom", Build_WhenADeclaredTunnelIsSeenOnBothEnds_ShouldSayItIsUpAndWhereFrom),
            ("Build_WhenAFirewallCannotBeRead_ShouldSayItAndLeaveItsTunnelsUnread", Build_WhenAFirewallCannotBeRead_ShouldSayItAndLeaveItsTunnelsUnread),
            ("Build_WhenADeclaredTunnelIsMissingFromAReadFirewall_ShouldSignalItAbsent", Build_WhenADeclaredTunnelIsMissingFromAReadFirewall_ShouldSignalItAbsent),
            ("Search_ShouldFindUnifiDevicesAndUndeclaredTunnels", Search_ShouldFindUnifiDevicesAndUndeclaredTunnels),
            ("Build_WhenAGatewayIsADeclaredFirewall_ShouldNameItRatherThanCallItUnknown", Build_WhenAGatewayIsADeclaredFirewall_ShouldNameItRatherThanCallItUnknown));

        void Build_WithAUnifiController_ShouldNameTheGatewayAndGiveEachHostItsPort()
        {
            var report = Report();

            var gateway = report.Gateways.Single(g => g.Ip == "172.21.3.1");
            var devices = report.UnifiDevices;
            Assert.Multiple(() =>
            {
                Assert.That(gateway is { Kind: NetworkGatewayKind.Unifi, Name: "udm-paris", Unifi: "UDM Pro · UniFi 4.1.13" }, Is.True);
                Assert.That(report.Gateways.Single(g => g.Ip == "10.30.0.1").FirewallId, Is.EqualTo("fw1"));
                Assert.That(report.Hosts.Single(h => h.Name == "pve-01").UnifiPort, Is.EqualTo("usw-paris · port 3"));
                Assert.That(report.Hosts.Single(h => h.Name == "pve-02").UnifiPort, Is.EqualTo("Wi-Fi · usw-paris"));
                Assert.That(report.Hosts.Single(h => h.Name == "lyon-01").UnifiPort, Is.Null);
                Assert.That(devices.Single(d => d.Device.Name == "udm-paris").GatewayIp, Is.EqualTo("172.21.3.1"));
                Assert.That(devices.Single(d => d.Device.Name == "usw-paris") is { DatacenterId: "paris", Clients: 2, GatewayIp: null }, Is.True);
                Assert.That(report.UnifiControllers.Single() is { Devices: 2, Clients: 2, Matched: 2 }, Is.True);
            });
        }

        void Build_WhenTunnelsAreReadButNotDeclared_ShouldShowThemOnceEvenIfSeenOnBothEnds()
        {
            var report = Report();

            var observed = report.ObservedTunnels.Where(o => o.DeclaredId is null).ToList();
            var lyonMetz = observed.Single(o => o.Name == "Metz");
            var nantes = observed.Single(o => o.Name == "Bureau Nantes");
            Assert.Multiple(() =>
            {
                Assert.That(observed, Has.Count.EqualTo(2));
                Assert.That(lyonMetz is { State: TunnelState.Down, DatacenterA: "lyon", DatacenterB: "metz" }, Is.True);
                Assert.That(lyonMetz.Sightings.Select(s => s.SourceName), Is.EquivalentTo(new[] { "fw-lyon", "fw-metz" }));
                Assert.That(nantes is { State: TunnelState.Up, DatacenterA: "lyon", DatacenterB: null }, Is.True);
                Assert.That(report.Links.Single(l => l.Tunnels.Contains("Metz")).Status, Is.EqualTo(NetworkTunnelStatus.Down));
                Assert.That(report.Attention.Any(a => a.Text.Contains("non déclaré", StringComparison.Ordinal)), Is.True);
            });
        }

        void Build_WhenADeclaredTunnelIsSeenOnBothEnds_ShouldSayItIsUpAndWhereFrom()
        {
            var report = Report();

            var tunnel = report.Tunnels.Single(t => t.Record.Id == "t1");
            Assert.Multiple(() =>
            {
                Assert.That(tunnel.Status, Is.EqualTo(NetworkTunnelStatus.Up));
                Assert.That(tunnel.Sightings.Select(s => s.SourceName), Is.EquivalentTo(new[] { "fw-lyon", "UniFi Paris" }));
                Assert.That(tunnel.StatusDetail, Does.Contain("établi sur fw-lyon (API REST pfSense)"));
                Assert.That(report.Links.Single(l => l.Tunnels.Contains("Paris ⇄ Lyon")).Status, Is.EqualTo(NetworkTunnelStatus.Up));
                Assert.That(report.ObservedTunnels.Single(o => o.DeclaredId == "t1").Sightings, Has.Count.EqualTo(2));
            });
        }

        void Build_WhenAFirewallCannotBeRead_ShouldSayItAndLeaveItsTunnelsUnread()
        {
            var report = Report([_LyonReading with { Error = "fw-lyon : clé ou compte refusé par l'API (401).", Tunnels = [] }, _MetzReading]);

            var tunnel = report.Tunnels.Single(t => t.Record.Id == "t2");
            Assert.Multiple(() =>
            {
                Assert.That(tunnel.Status, Is.EqualTo(NetworkTunnelStatus.Unread));
                Assert.That(tunnel.StatusDetail, Does.Contain("401"));
                Assert.That(report.Firewalls.Single(f => f.Access.Id == "fw1").Error, Does.Contain("401"));
                Assert.That(report.Attention.Any(a => a.Title == "fw-lyon" && a.Text.StartsWith("fw-lyon non lu", StringComparison.Ordinal) && a.Text.Contains("401", StringComparison.Ordinal)),
                    Is.True);
            });
        }

        void Build_WhenADeclaredTunnelIsMissingFromAReadFirewall_ShouldSignalItAbsent()
        {
            var report = Report();

            var tunnel = report.Tunnels.Single(t => t.Record.Id == "t2");
            Assert.Multiple(() =>
            {
                Assert.That(tunnel.Status, Is.EqualTo(NetworkTunnelStatus.Absent), "extrémité nommée par l'accès du pare-feu");
                Assert.That(tunnel.StatusDetail, Does.Contain("fw-lyon"));
                Assert.That(report.Attention.Any(a => a.Level == NetworkAttentionLevel.Warning && a.Text.Contains("Lyon ⇄ Lille", StringComparison.Ordinal)), Is.True);
                Assert.That(report.Tunnels.Single(t => t.Record.Id == "t3") is { Status: NetworkTunnelStatus.Unread, StatusDetail: null }, Is.True, "aucun pare-feu ne le porte");
            });
        }

        void Search_ShouldFindUnifiDevicesAndUndeclaredTunnels()
        {
            var report = Report();

            Assert.Multiple(() =>
            {
                Assert.That(NetworkSearch.Find(report, "usw").Single().Kind, Is.EqualTo(NetworkSearchKind.Unifi));
                Assert.That(NetworkSearch.Find(report, "Nantes").Single().Kind, Is.EqualTo(NetworkSearchKind.Tunnel));
                Assert.That(NetworkSearch.Find(report, "192.168.10.7").Any(h => h is { Kind: NetworkSearchKind.Tunnel, Contains: true }), Is.True);
            });
        }

        void Build_WhenAGatewayIsADeclaredFirewall_ShouldNameItRatherThanCallItUnknown()
        {
            var report = Report();

            var gateway = report.Gateways.Single(g => g.Ip == "10.40.8.254");
            Assert.Multiple(() =>
            {
                Assert.That(gateway is { Kind: NetworkGatewayKind.Device, Name: "fw-metz", Role: NetworkDeviceRole.Firewall }, Is.True);
                Assert.That(report.Attention.Any(a => a.Text.Contains("10.40.8.254 inconnue", StringComparison.Ordinal)), Is.False, "ni inconnue, ni contradiction");
            });
        }
    }
}
