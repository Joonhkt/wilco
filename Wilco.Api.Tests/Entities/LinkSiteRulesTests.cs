using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reverse proxies in the Links view: published links, proxy box, port of a destination server.</summary>
[TestFixture]
public sealed class LinkSiteRulesTests
{
    private static LinkEndDto Vm(int id, string name, string address) =>
        new() { Kind = LinkEndKind.Vm, DatacenterId = "paris", VmId = id, Name = name, Address = address };

    private static readonly LinkEndDto Traefik = Vm(301, "traefik-01", "172.21.0.41");
    private static readonly LinkEndDto Forgejo = Vm(302, "forgejo-01", "172.21.0.54");
    private static readonly LinkEndDto Db = Vm(306, "db-01", "172.21.0.60");

    private static ReverseProxyReadingDto Reading(string address, ReverseProxyReadState state = ReverseProxyReadState.Read) => new()
    {
        Proxy = new ReverseProxyDto { Id = "p1", Name = "Traefik", Kind = ReverseProxyKind.Traefik, Address = address },
        State = state, LetsEncrypt = true,
        Sites =
        [
            new ReverseProxySiteDto { Host = "forgejo.example.com", Targets = ["http://172.21.0.54:3000"], Application = "Forgejo" },
            new ReverseProxySiteDto { Host = "uptime.example.net", Targets = ["172.21.0.42:3001"], Application = "Uptime Kuma" }
        ]
    };

    private static readonly GuestLinkDto[] Links =
    [
        new() { From = Traefik, To = Forgejo, Port = 3000 },
        new() { From = Forgejo, To = Db, Port = 5432 },
        new() { From = new LinkEndDto { Kind = LinkEndKind.Internet, Name = "Internet" }, To = Traefik, Port = 443 }
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Publish_WhenProxyNamedOrAddressedLikeTheVm_ShouldPublishItsLinkAndMarkItsBox ("http://traefik.example.com:8090/traefik")""", () => Publish_WhenProxyNamedOrAddressedLikeTheVm_ShouldPublishItsLinkAndMarkItsBox("http://traefik.example.com:8090/traefik")),
            ("""Publish_WhenProxyNamedOrAddressedLikeTheVm_ShouldPublishItsLinkAndMarkItsBox ("http://172.21.0.41:8080")""", () => Publish_WhenProxyNamedOrAddressedLikeTheVm_ShouldPublishItsLinkAndMarkItsBox("http://172.21.0.41:8080")),
            ("Publish_WhenNoVmIsTheProxy_ShouldPublishNothing", Publish_WhenNoVmIsTheProxy_ShouldPublishNothing),
            ("Publish_WhenNameDiffersButVmRunsTheProxy_ShouldStillRecognizeIt", Publish_WhenNameDiffersButVmRunsTheProxy_ShouldStillRecognizeIt),
            ("Publish_WhenProxyUnreadable_ShouldIgnoreIt", Publish_WhenProxyUnreadable_ShouldIgnoreIt),
            ("""IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex ("traefik-01", true)""", () => IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex("traefik-01", true)),
            ("""IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex ("traefik2", true)""", () => IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex("traefik2", true)),
            ("""IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex ("traefik", true)""", () => IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex("traefik", true)),
            ("""IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex ("traefikfoo", false)""", () => IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex("traefikfoo", false)),
            ("""IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex ("old-traefik", false)""", () => IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex("old-traefik", false)),
            ("""TargetPort_WhenRead_ShouldGiveThePort ("172.21.0.54:3000", 3000)""", () => TargetPort_WhenRead_ShouldGiveThePort("172.21.0.54:3000", 3000)),
            ("""TargetPort_WhenRead_ShouldGiveThePort ("http://172.21.0.55", 80)""", () => TargetPort_WhenRead_ShouldGiveThePort("http://172.21.0.55", 80)),
            ("""TargetPort_WhenRead_ShouldGiveThePort ("https://172.21.0.55", 443)""", () => TargetPort_WhenRead_ShouldGiveThePort("https://172.21.0.55", 443)),
            ("""TargetPort_WhenRead_ShouldGiveThePort ("[fe80::1]:8443", 8443)""", () => TargetPort_WhenRead_ShouldGiveThePort("[fe80::1]:8443", 8443)),
            ("""TargetPort_WhenRead_ShouldGiveThePort ("172.21.0.55", null)""", () => TargetPort_WhenRead_ShouldGiveThePort("172.21.0.55", null)));

        void Publish_WhenProxyNamedOrAddressedLikeTheVm_ShouldPublishItsLinkAndMarkItsBox(string address)
        {
            var (links, boxes) = LinkSiteRules.Publish(Links, [Reading(address)], (_, _) => false);

            Assert.Multiple(() =>
            {
                Assert.That(links[0].Published?.Site.Host, Is.EqualTo("forgejo.example.com"));
                Assert.That(links[0].Published?.LetsEncrypt, Is.True);
                Assert.That(links[1].Published, Is.Null);
                Assert.That(boxes, Is.EqualTo(new[] { new LinkProxyBoxDto(Traefik.Key, "Traefik", 2) }));
            });
        }

        void Publish_WhenNoVmIsTheProxy_ShouldPublishNothing()
        {
            // A VM that reaches a server of a site is not the proxy for all that (neither its name, nor its address, nor its services).
            var (links, boxes) = LinkSiteRules.Publish(Links, [Reading("http://edge.example.com:8080")], (_, _) => false);

            Assert.That((links.All(l => l.Published is null), boxes.Count), Is.EqualTo((true, 0)));
        }

        void Publish_WhenNameDiffersButVmRunsTheProxy_ShouldStillRecognizeIt()
        {
            var (links, boxes) = LinkSiteRules.Publish(Links, [Reading("http://edge.example.com:8080")], (end, kind) => end.Name == "traefik-01" && kind == ReverseProxyKind.Traefik);

            Assert.That((links[0].Published?.Site.Host, boxes.Count), Is.EqualTo(("forgejo.example.com", 1)));
        }

        void Publish_WhenProxyUnreadable_ShouldIgnoreIt()
        {
            var (links, boxes) = LinkSiteRules.Publish(Links, [Reading("http://172.21.0.41:8080", ReverseProxyReadState.Failed)], (_, _) => true);

            Assert.That((links.All(l => l.Published is null), boxes.Count), Is.EqualTo((true, 0)));
        }

        void IsProxy_WhenNameComparedToHost_ShouldAcceptNameOrNameWithIndex(string name, bool expected)
        {
            var proxy = new ReverseProxyDto { Id = "p", Name = "Traefik", Address = "http://traefik.example.com:8090" };

            Assert.That(LinkSiteRules.IsProxy(Vm(1, name, "10.0.0.9"), proxy, strong: false), Is.EqualTo(expected));
        }

        void TargetPort_WhenRead_ShouldGiveThePort(string target, int? expected)
        {
            Assert.That(LinkSiteRules.TargetPort(target), Is.EqualTo(expected));
        }
    }
}
