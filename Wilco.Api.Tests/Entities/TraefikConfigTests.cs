using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Names read in the rule of a Traefik router: arguments between backticks, regular expressions, negations.</summary>
[TestFixture]
public sealed class TraefikConfigTests
{
    [Test]
    public void Hosts_WhenHostRegexpHasGroup_ShouldNotTruncate()
    {
        var hosts = TraefikConfig.Hosts("HostRegexp(`^(www|api)\\.exemple$`)");

        Assert.That(hosts, Is.EqualTo(new[] { "^(www|api)\\.exemple$" }));
    }

    [Test]
    public void Hosts_WhenNegatedHost_ShouldIgnoreIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TraefikConfig.Hosts("Host(`a.example.com`) && !Host(`b.example.com`)"), Is.EqualTo(new[] { "a.example.com" }));
            Assert.That(TraefikConfig.Hosts("Host(`a.example.com`) && ! Host(`b.example.com`)"), Is.EqualTo(new[] { "a.example.com" }));
            Assert.That(TraefikConfig.Hosts("Host(`a.example.com`) && !(Host(`b.example.com`) || Host(`c.example.com`))"), Is.EqualTo(new[] { "a.example.com" }));
        });
    }

    [Test]
    public void Hosts_WhenARegexpUsesALookahead_ShouldKeepItsBangAndQuotes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TraefikConfig.Hosts("HostRegexp(`^(?!www)\\.exemple$`)"), Is.EqualTo(new[] { "^(?!www)\\.exemple$" }));
            Assert.That(TraefikConfig.Hosts("Host(`a!b.example.com`) && !Host(`c.example.com`)"), Is.EqualTo(new[] { "a!b.example.com" }));
            Assert.That(TraefikConfig.Hosts("Host(`a.example.com`) && !PathPrefix(`/x`)"), Is.EqualTo(new[] { "a.example.com" }));
        });
    }

    [Test]
    public void Hosts_WhenSeveralHostsAndCalls_ShouldKeepThemAll()
    {
        Assert.That(TraefikConfig.Hosts("Host(`A.example.com`, `b.example.com`) || (Host(\"c.example.com\") && PathPrefix(`/api`))"),
            Is.EqualTo(new[] { "a.example.com", "b.example.com", "c.example.com" }));
    }
}
