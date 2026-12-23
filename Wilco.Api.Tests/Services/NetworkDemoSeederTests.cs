using Wilco.Api.Services;
using Wilco.Demo;

namespace Wilco.Api.Tests.Services;

/// <summary>Network report demo: Wilco's SSH key is only created if a demo firewall is read over played SSH.</summary>
[TestFixture]
public sealed class NetworkDemoSeederTests
{
    private static NetworkDemoOptions Demo(string? shellUrl, params string[] modes) => new()
    {
        FirewallShellUrl = shellUrl,
        Firewalls = modes.Select((mode, i) => new DemoFirewallOptions { Name = $"fw-{i}", GatewayIp = $"192.168.{100 + i}.1", Mode = mode, Address = "fw" }).ToList()
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NeedsWilcoKey_WhenShellIsRealOrNoFirewallUsesSsh_ShouldBeFalse", NeedsWilcoKey_WhenShellIsRealOrNoFirewallUsesSsh_ShouldBeFalse),
            ("NeedsWilcoKey_WhenAnSshFirewallIsPlayedByTheSimulatedShell_ShouldBeTrue", NeedsWilcoKey_WhenAnSshFirewallIsPlayedByTheSimulatedShell_ShouldBeTrue));

        void NeedsWilcoKey_WhenShellIsRealOrNoFirewallUsesSsh_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkDemoSeeder.NeedsWilcoKey(false, Demo("http://fake-services:8090/strongswan", "Ssh")), Is.False, "shell réel");
                Assert.That(NetworkDemoSeeder.NeedsWilcoKey(true, Demo(null, "Ssh")), Is.False, "pas de faux service SSH");
                Assert.That(NetworkDemoSeeder.NeedsWilcoKey(true, Demo("http://fake-services:8090/strongswan", "Api")), Is.False, "pare-feu lus par API");
            });
        }

        void NeedsWilcoKey_WhenAnSshFirewallIsPlayedByTheSimulatedShell_ShouldBeTrue() =>
            Assert.That(NetworkDemoSeeder.NeedsWilcoKey(true, Demo("http://fake-services:8090/strongswan", "Api", "ssh")), Is.True);
    }
}
