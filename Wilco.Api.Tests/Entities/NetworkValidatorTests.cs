using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NetworkValidatorTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Device_ShouldRequireANameAFullAddressAndAShortDescription", Device_ShouldRequireANameAFullAddressAndAShortDescription),
            ("Tunnel_ShouldRequireBothEndpointsAndValidNetworksOnEachSide", Tunnel_ShouldRequireBothEndpointsAndValidNetworksOnEachSide),
            ("""Vlan_ShouldCheckTagNameAndColor (20, "dmz", "#E07070", true)""", () => Vlan_ShouldCheckTagNameAndColor(20, "dmz", "#E07070", true)),
            ("Vlan_ShouldCheckTagNameAndColor (20, null, null, true)", () => Vlan_ShouldCheckTagNameAndColor(20, null, null, true)),
            ("""Vlan_ShouldCheckTagNameAndColor (0, "dmz", null, false)""", () => Vlan_ShouldCheckTagNameAndColor(0, "dmz", null, false)),
            ("Vlan_ShouldCheckTagNameAndColor (4095, null, null, false)", () => Vlan_ShouldCheckTagNameAndColor(4095, null, null, false)),
            ("""Vlan_ShouldCheckTagNameAndColor (20, null, "rouge", false)""", () => Vlan_ShouldCheckTagNameAndColor(20, null, "rouge", false)),
            ("""Vlan_ShouldCheckTagNameAndColor (20, "un nom bien trop long pour un VLAN !", null, false)""", () => Vlan_ShouldCheckTagNameAndColor(20, "un nom bien trop long pour un VLAN !", null, false)),
            ("PortList_ShouldKeepValidPortsOnly", PortList_ShouldKeepValidPortsOnly));

        void Device_ShouldRequireANameAFullAddressAndAShortDescription()
        {
            var valid = new NetworkDeviceRequest { Name = "fw-paris", Ip = "172.21.3.1", Role = NetworkDeviceRole.Firewall };

            Assert.Multiple(() =>
            {
                Assert.That(NetworkValidator.Device(valid), Is.Null);
                Assert.That(NetworkValidator.Device(valid with { Name = " " }), Is.Not.Null);
                Assert.That(NetworkValidator.Device(valid with { Ip = "172.21.3" }), Is.Not.Null);
                Assert.That(NetworkValidator.Device(valid with { Role = (NetworkDeviceRole)42 }), Is.Not.Null);
                Assert.That(NetworkValidator.Device(valid with { Description = new string('x', NetworkValidator.DescriptionMax + 1) }), Is.Not.Null);
            });
        }

        void Tunnel_ShouldRequireBothEndpointsAndValidNetworksOnEachSide()
        {
            var valid = new NetworkTunnelRequest { Name = "Paris ⇄ Metz", EndpointA = "fw-paris", EndpointB = "10.40.8.254", NetworksA = "172.21.3.0/24", NetworksB = "10.40.8.0/24, 10.40.9.0/24" };

            Assert.Multiple(() =>
            {
                Assert.That(NetworkValidator.Tunnel(valid), Is.Null);
                Assert.That(NetworkValidator.Tunnel(valid with { EndpointB = "" }), Is.Not.Null);
                Assert.That(NetworkValidator.Tunnel(valid with { NetworksA = "" }), Is.Not.Null);
                Assert.That(NetworkValidator.Tunnel(valid with { NetworksB = "10.40.8.0/24, lyon" }), Does.Contain("« lyon »"));
            });
        }

        void Vlan_ShouldCheckTagNameAndColor(int tag, string? name, string? color, bool valid) =>
            Assert.That(NetworkValidator.Vlan(tag, new NetworkVlanRequest { Name = name, Color = color }) is null, Is.EqualTo(valid));

        void PortList_ShouldKeepValidPortsOnly() =>
            Assert.That(NetworkReport.PortList("22, 3389;8006 x 0 70000 22"), Is.EqualTo(new[] { 22, 3389, 8006 }));
    }
}
