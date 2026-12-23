using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClipboardClientStateTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static ClientDetailDto Detail(params ClientAlertDto[] alerts) => new()
    {
        Client = new ClientDto { Code = "delta", Name = "Delta SA", DatacenterId = "dc1", Pool = "delta", AppVersion = "2.11.0" },
        Datacenter = new DatacenterRef("dc1", "Clients", DatacenterProtection.Production),
        Vms =
        [
            new ClientVmDto { VmId = 100, Name = "delta-web", Status = "running" },
            new ClientVmDto { VmId = 101, Name = "delta-web-01", Status = "stopped" }
        ],
        Alerts = alerts
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClientState_WhenChecksAreRead_ShouldAddVpnCertificateAndChannel", ClientState_WhenChecksAreRead_ShouldAddVpnCertificateAndChannel),
            ("ClientState_WhenOneVmIsStopped_ShouldCountRunningAndNameTheStoppedOne", ClientState_WhenOneVmIsStopped_ShouldCountRunningAndNameTheStoppedOne),
            ("ClientState_WhenNothingIsKnown_ShouldOmitTheLinesWithoutData", ClientState_WhenNothingIsKnown_ShouldOmitTheLinesWithoutData));

        void ClientState_WhenChecksAreRead_ShouldAddVpnCertificateAndChannel()
        {
            var checks = new ClientChecksDto
            {
                Code = "delta", ReadAt = _Now.AddMinutes(-2),
                Vpn = new ClientVpnDto { State = ClientVpnState.TunnelDown },
                Certificate = new ClientCertificateDto { DaysLeft = 41, Host = "app.delta.example" },
                Version = new ClientVersionDto { Installed = "2.11.0", Channel = new AppChannel("Stable", "green", 8) }
            };

            var text = ClipboardText.ClientState(Detail(), checks, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("VPN : VPN coupé"));
                Assert.That(text, Does.Contain("Certificat : 41 j restants (app.delta.example)"));
                Assert.That(text, Does.Contain("Version : 2.11.0 (Stable)"));
            });
        }

        void ClientState_WhenOneVmIsStopped_ShouldCountRunningAndNameTheStoppedOne()
        {
            var alert = new ClientAlertDto { Kind = ClientAlertKind.VmStopped, VmId = 101, Subject = "delta-web-01", StoppedAt = _Now.AddHours(-3) };

            var lines = ClipboardText.ClientState(Detail(alert), null, _Now).Split('\n');

            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Is.EqualTo("Delta SA (delta), datacenter Clients"));
                Assert.That(lines[1], Does.StartWith("VM en marche : 1/2 · delta-web-01 arrêtée depuis "));
                Assert.That(lines, Has.Some.StartsWith("Version : 2.11.0"));
                Assert.That(lines[^1], Does.StartWith("Lu le : "));
            });
        }

        void ClientState_WhenNothingIsKnown_ShouldOmitTheLinesWithoutData()
        {
            var text = ClipboardText.ClientState(Detail(), new ClientChecksDto { Code = "delta", Pending = true }, _Now);

            Assert.That(text, Does.Not.Contain("VPN").And.Not.Contain("Certificat").And.Not.Contain("Dernière opération"));
        }
    }
}
