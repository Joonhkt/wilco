using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Access chain of a client: each link reachable, down or not checked according to the checks read in the background.</summary>
[TestFixture]
public sealed class ClientAccessChainTests
{
    private static readonly ClientVmDto[] _Vms =
    [
        new() { VmId = 1, Name = "acme-app-01", Role = "Application", Status = "running" },
        new() { VmId = 2, Name = "acme-db-01", Role = "MariaDB", Status = "running" },
        new() { VmId = 3, Name = "acme-web-01", Role = "Web", Status = "stopped" }
    ];

    [TestCase(1, ChainLinkState.Degraded)]
    [TestCase(0, ChainLinkState.Down)]
    public void Build_WhenTheVpnPingIsLost_ShouldBeDegradedOrDown(int received, ChainLinkState expected)
    {
        var checks = new ClientChecksDto { Code = "delta", Vpn = new ClientVpnDto { State = ClientVpnState.PingFailed, PingSent = 4, PingReceived = received } };

        Assert.That(ClientAccessChainRules.Build(checks, _Vms).Vpn, Is.EqualTo(expected));
    }

    [Test]
    public void Build_WhenAllIsWell_ShouldLinkEverything()
    {
        var checks = new ClientChecksDto
        {
            Code = "acme",
            Certificate = new ClientCertificateDto { Host = "app.acme.example", DnsAddresses = ["203.0.113.24"], DnsMatches = true, DaysLeft = 71, Valid = true },
            Services = new ClientServicesDto
            {
                State = ClientConnectorState.Ok,
                Services = [new ClientServiceDto { Name = "web", Family = "Web", Status = UptimeStatus.Up }, new ClientServiceDto { Name = "api", Family = "API", Status = UptimeStatus.Up }]
            },
            Vpn = new ClientVpnDto { State = ClientVpnState.Up }
        };

        var chain = ClientAccessChainRules.Build(checks, _Vms);

        Assert.Multiple(() =>
        {
            Assert.That(new[] { chain.UsersToDns, chain.DnsToHttps, chain.HttpsToFirewall, chain.FirewallToApp, chain.Vpn }, Has.All.EqualTo(ChainLinkState.Ok));
            Assert.That(chain.HasVpn, Is.True);
            Assert.That(chain.AppVm?.Name, Is.EqualTo("acme-app-01"));
        });
    }

    [Test]
    public void Build_WhenApiDownAndVpnCut_ShouldCutThoseLinks()
    {
        var checks = new ClientChecksDto
        {
            Code = "acme",
            Certificate = new ClientCertificateDto { Host = "app.acme.example", DnsAddresses = ["198.51.100.9"], DnsMatches = false, DaysLeft = -1 },
            Services = new ClientServicesDto
            {
                State = ClientConnectorState.Ok,
                Services = [new ClientServiceDto { Name = "web", Family = "Web", Status = UptimeStatus.Up }, new ClientServiceDto { Name = "api", Family = "API", Status = UptimeStatus.Down }]
            },
            Vpn = new ClientVpnDto { State = ClientVpnState.PingFailed }
        };

        var chain = ClientAccessChainRules.Build(checks, _Vms);

        Assert.Multiple(() =>
        {
            Assert.That(chain.UsersToDns, Is.EqualTo(ChainLinkState.Ok));
            Assert.That(chain.DnsToHttps, Is.EqualTo(ChainLinkState.Down), "le domaine pointe ailleurs");
            Assert.That(chain.HttpsToFirewall, Is.EqualTo(ChainLinkState.Down), "certificat expiré");
            Assert.That(chain.FirewallToApp, Is.EqualTo(ChainLinkState.Ok), "le web répond");
            Assert.That(chain.AppServices, Is.EqualTo(new[] { new ChainService("Web", true), new ChainService("API", false) }));
            Assert.That(chain.Vpn, Is.EqualTo(ChainLinkState.Down));
        });
    }

    [Test]
    public void Build_WhenNothingIsRead_ShouldLeaveLinksUncheckedAndNoVpn()
    {
        var chain = ClientAccessChainRules.Build(new ClientChecksDto { Code = "acme" }, []);

        Assert.Multiple(() =>
        {
            Assert.That(new[] { chain.UsersToDns, chain.DnsToHttps, chain.HttpsToFirewall, chain.FirewallToApp, chain.Vpn },
                Has.All.EqualTo(ChainLinkState.Unchecked));
            Assert.That(chain.HasVpn, Is.False);
            Assert.That(chain.AppVm, Is.Null);
        });
    }
}
