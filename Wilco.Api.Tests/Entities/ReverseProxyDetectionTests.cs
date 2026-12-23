using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ReverseProxyDetectionTests
{
    private static GuestServicesDto Guest(int vmId, string name, string address, params string[] services) => new()
    {
        VmId = vmId, Name = name, Address = address, Services = [.. services.Select(s => new GuestServiceDto { Name = s, Port = 443 })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Detect_WhenVmsRunTraefikOrHaproxy_ShouldProposeThemOnceAndSkipKnownHosts", Detect_WhenVmsRunTraefikOrHaproxy_ShouldProposeThemOnceAndSkipKnownHosts),
            ("Detect_WhenADetectedProxyWasDeleted_ShouldNeverDeclareItAgain", Detect_WhenADetectedProxyWasDeleted_ShouldNeverDeclareItAgain),
            ("Host_ShouldReadTheHostOfAnUrlOrAnAddress", Host_ShouldReadTheHostOfAnUrlOrAnAddress),
            ("Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem (new[] { 80, 443, 9000 }, 9000)", () => Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem(new[] { 80, 443, 9000 }, 9000)),
            ("Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem (new[] { 80, 443, 8080, 9000 }, 8080)", () => Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem(new[] { 80, 443, 8080, 9000 }, 8080)),
            ("Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem (new[] { 80, 443 }, 8080)", () => Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem(new[] { 80, 443 }, 8080)));

        void Detect_WhenVmsRunTraefikOrHaproxy_ShouldProposeThemOnceAndSkipKnownHosts()
        {
            GuestServicesDto[] guests =
            [
                Guest(9001, "traefik-01", "192.0.2.10", "Traefik", "SSH"), Guest(210201, "haproxy-01", "172.21.0.201", "HAProxy"),
                Guest(210202, "haproxy-02", "172.21.0.202", "HAProxy"), Guest(101, "web-01", "172.21.0.10", "nginx")
            ];

            var found = ReverseProxyDetection.Detect(guests, ["172.21.0.202"]);

            Assert.Multiple(() =>
            {
                Assert.That(found.Select(p => p.Name), Is.EqualTo(new[] { "Traefik traefik-01", "HAProxy haproxy-01" }), "haproxy-02 déjà déclaré, nginx n'est pas un proxy suivi");
                Assert.That(found[0] is { Kind: ReverseProxyKind.Traefik, Address: "http://192.0.2.10:8080" }, Is.True, "Traefik lu par son API");
                Assert.That(found[1] is { Kind: ReverseProxyKind.HaProxy, Address: "172.21.0.201", Username: "wilco-ro", ConfigPath: "/etc/haproxy/haproxy.cfg" }, Is.True);
                Assert.That(found[1].Note, Does.Contain("haproxy-01"));
            });
        }

        void Detect_WhenADetectedProxyWasDeleted_ShouldNeverDeclareItAgain()
        {
            // Deleted, it was declared again at the next opening of the page.
            var ignored = ReverseProxyDetection.IgnoredHosts(ReverseProxyDetection.WithIgnored("", "http://192.0.2.10:8080"));

            var found = ReverseProxyDetection.Detect([Guest(9001, "traefik-01", "192.0.2.10", "Traefik")], [], ignored);

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.Empty);
                Assert.That(ignored, Is.EqualTo(new[] { "192.0.2.10" }));
                Assert.That(ReverseProxyDetection.WithIgnored("192.0.2.10", "http://192.0.2.10:9000"), Is.Null, "déjà écarté");
                Assert.That(ReverseProxyDetection.WithIgnored("192.0.2.10", "172.21.0.201"), Is.EqualTo("192.0.2.10, 172.21.0.201"));
                Assert.That(ReverseProxyDetection.WithIgnored("192.0.2.10, 192.0.2.11", "172.21.0.201", 24), Is.EqualTo("192.0.2.11, 172.21.0.201"), "plein : la plus ancienne cède");
            });
        }

        void Host_ShouldReadTheHostOfAnUrlOrAnAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReverseProxyDetection.Host("http://192.0.2.10:8080"), Is.EqualTo("192.0.2.10"));
                Assert.That(ReverseProxyDetection.Host("172.21.0.201"), Is.EqualTo("172.21.0.201"));
                Assert.That(ReverseProxyDetection.Host("172.21.0.201:2222"), Is.EqualTo("172.21.0.201"));
            });
        }

        void Detect_WhenTraefikListensOnPorts_ShouldTakeItsApiPortFromThem(int[] ports, int api)
        {
            // The API was looked for on 8080 even when the services showed another port.
            var guest = new GuestServicesDto
            {
                VmId = 9001, Name = "traefik-01", Address = "192.0.2.10", Services = [.. ports.Select(p => new GuestServiceDto { Name = "Traefik", Port = p })]
            };

            Assert.That(ReverseProxyDetection.Detect([guest], []).Single().Address, Is.EqualTo($"http://192.0.2.10:{api}"));
        }
    }
}
