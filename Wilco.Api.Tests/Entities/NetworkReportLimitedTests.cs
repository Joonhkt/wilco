using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network report of a limited reader: the tunnels and appliances of datacenters they cannot see are neither listed nor counted.</summary>
[TestFixture]
public sealed class NetworkReportLimitedTests
{
    private static NetworkDatacenterFacts Alpha() => new()
    {
        Id = "alpha", Name = "Alpha", FirewallEnabled = true,
        Nodes =
        [
            new NetworkHostFacts
            {
                Name = "pve-a1", Kind = NetworkHostKind.Node, Version = "9.0.3", ManagementIp = "198.51.100.11",
                Interfaces = [new NodeInterfaceDto { Name = "vmbr0", Type = "bridge", Active = true, Cidr = "198.51.100.11/24", Gateway = "198.51.100.1" }]
            }
        ]
    };

    private static NetworkTunnelRecordDto Tunnel(string id, string[] a, string[] b) => new() { Id = id, Name = id, EndpointA = "203.0.113.1", EndpointB = "203.0.113.2", NetworksA = a, NetworksB = b };

    private static NetworkDeviceDto Device(string id, string ip) => new() { Id = id, Name = id, Ip = ip, Role = NetworkDeviceRole.Firewall };

    private static NetworkReportDto Build(bool limited) => NetworkReport.Build(new NetworkReportInput
    {
        Datacenters = [Alpha()],
        Devices = [Device("fw-alpha", "198.51.100.1"), Device("fw-elsewhere", "192.0.2.1")],
        Tunnels = [Tunnel("vpn-alpha", ["198.51.100.0/24"], ["192.0.2.0/24"]), Tunnel("vpn-elsewhere", ["192.0.2.0/24"], ["203.0.113.0/24"])],
        LimitedToDatacenters = limited
    });

    [Test]
    public void GetReport_WhenReaderSeesOneDatacenter_ShouldFilterTunnelsAndDevices()
    {
        var limited = Build(true);

        Assert.Multiple(() =>
        {
            Assert.That(limited.Tunnels.Select(t => t.Record.Id), Is.EqualTo(new[] { "vpn-alpha" }));
            Assert.That(limited.Devices.Select(d => d.Id), Is.EqualTo(new[] { "fw-alpha" }));
            Assert.That(limited.Security.Tunnels, Is.EqualTo(1));
        });
    }

    [Test]
    public void GetReport_WhenReaderSeesEverything_ShouldKeepEveryTunnelAndDevice()
    {
        var all = Build(false);

        Assert.Multiple(() =>
        {
            Assert.That(all.Tunnels, Has.Count.EqualTo(2));
            Assert.That(all.Devices, Has.Count.EqualTo(2));
            Assert.That(all.Security.Tunnels, Is.EqualTo(2));
        });
    }
}
