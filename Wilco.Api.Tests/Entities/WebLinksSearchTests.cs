using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Search of the Web links page: all words found, case ignored, empty = all.</summary>
[TestFixture]
public sealed class WebLinksSearchTests
{
    [Test]
    public void MatchesSearch_WhenWordsAreFoundInAnyText_ShouldMatchIgnoringCase()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WebLinks.MatchesSearch(null, ["Labo"]), Is.True);
            Assert.That(WebLinks.MatchesSearch("  ", []), Is.True);
            Assert.That(WebLinks.MatchesSearch("LABO pve", ["Labo", "pve-demo1"]), Is.True);
            Assert.That(WebLinks.MatchesSearch("labo pbs", ["Labo", "pve-demo1"]), Is.False);
            Assert.That(WebLinks.MatchesSearch("192.0", [null, "192.0.2.11"]), Is.True);
        });
    }
}
