using Entities.Models;
using Wilco.Api.LinkedModules;

namespace Wilco.Api.Tests.LinkedModules;

[TestFixture]
public sealed class SameServerTests
{
    [TestCase("a b", "b a", nameof(Sameness.Same))]
    [TestCase("a b", "a", nameof(Sameness.Unproven))]
    [TestCase("a b", "b c", nameof(Sameness.Unproven))]
    [TestCase("a b", "c", nameof(Sameness.Other))]
    [TestCase("a", "", nameof(Sameness.Unproven))]
    [TestCase("", "", nameof(Sameness.Unproven))]
    [TestCase(null, "a", nameof(Sameness.Unproven))]
    [TestCase("a", null, nameof(Sameness.Unproven))]
    public void Of_WhenBothAreRead_ShouldOnlyConcludeOnWhatProves(string? here, string? there, string expected) =>
        Assert.That(SameServer.Of(Set(here), Set(there)).ToString(), Is.EqualTo(expected));

    [TestCase("AB:CD", "main", "ab:cd", "main", nameof(Sameness.Same))]
    [TestCase("AB:CD", "main", "AB:CE", "main", nameof(Sameness.Other))]
    [TestCase("AB:CD", "main", "AB:CD", "other", nameof(Sameness.Other))]
    [TestCase("AB:CD", "main other", "AB:CD", "main", nameof(Sameness.Unproven))]
    [TestCase(null, "main", "AB:CD", "main", nameof(Sameness.Unproven))]
    [TestCase("AB:CD", null, "AB:CD", "main", nameof(Sameness.Unproven))]
    public void OfPbs_WhenBothAreRead_ShouldWantTheCertificateAndTheDatastores(string? here, string? stores, string? there, string? others, string expected) =>
        Assert.That(SameServer.OfPbs(new PbsSigns(here, Set(stores)), new PbsSigns(there, Set(others))).ToString(), Is.EqualTo(expected));

    [Test]
    public void OfSites_WhenTheSameNamesGoElsewhere_ShouldProveNothing()
    {
        ReverseProxySiteDto[] here = [Site("www.example.org", "192.0.2.1:80")];

        Assert.Multiple(() =>
        {
            Assert.That(SameServer.OfSites(here, [Site("www.example.org", "192.0.2.1:80")]), Is.EqualTo(Sameness.Same));
            Assert.That(SameServer.OfSites(here, [Site("www.example.org", "192.0.2.9:80")]), Is.EqualTo(Sameness.Unproven));
            Assert.That(SameServer.OfSites(here, [Site("git.example.net", "192.0.2.1:80")]), Is.EqualTo(Sameness.Other));
            Assert.That(SameServer.OfSites(null, here), Is.EqualTo(Sameness.Unproven));
        });
    }

    private static ReverseProxySiteDto Site(string host, string target) => new() { Host = host, Targets = [target] };

    private static HashSet<string>? Set(string? names) => names?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
}
