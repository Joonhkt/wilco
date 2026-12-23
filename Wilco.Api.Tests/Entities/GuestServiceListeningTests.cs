using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Firewall rule crossed with the services read: "nobody listens" only holds for a port the reading would show.</summary>
[TestFixture]
public sealed class GuestServiceListeningTests
{
    private static GuestServicesDto Read(IReadOnlyList<int>? listening = null, params int[] shown) => new()
    {
        Services = [.. shown.Select(p => new GuestServiceDto { Port = p })], ListeningPorts = listening ?? []
    };

    [TestCase("135/tcp")]
    [TestCase("139")]
    [TestCase("111/tcp")]
    [TestCase("50000/tcp")]
    [TestCase("80,135/tcp")]
    public void Listening_WhenPortIsHiddenFromTheList_ShouldNotSayNobodyListens(string port) =>
        Assert.That(GuestServiceRules.Listening(Read(shown: 22), port), Is.Not.False);

    [Test]
    public void Listening_WhenHiddenPortIsInTheRawList_ShouldBeTrue() =>
        Assert.That(GuestServiceRules.Listening(Read([135, 8081], shown: 22), "135/tcp"), Is.True);

    [Test]
    public void Listening_WhenSystemProgramHoldsAnOrdinaryPort_ShouldBeTrue() =>
        Assert.That(GuestServiceRules.Listening(Read([8081], shown: 22), "8081/tcp"), Is.True, "port tenu par un programme du système : caché de la liste, mais il écoute");

    [TestCase("135/tcp")]
    [TestCase("50000/tcp")]
    public void Listening_WhenRawListIsReadAndHiddenPortIsNotIn_ShouldBeFalse(string port) =>
        Assert.That(GuestServiceRules.Listening(Read([22], shown: 22), port), Is.False);

    [Test]
    public void Listening_WhenOrdinaryPortHasNoListener_ShouldStillBeFalse() =>
        Assert.That(GuestServiceRules.Listening(Read([22], shown: 22), "8443/tcp"), Is.False);

    [Test]
    public void Listening_WhenPortShown_ShouldBeTrue() =>
        Assert.That(GuestServiceRules.Listening(Read(shown: 443), "443/tcp"), Is.True);
}
