using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Tile of an integration: the notification summary is a bonus; when absent, the tile says "—", never a false zero.</summary>
[TestFixture]
public sealed class IntegrationTileTests
{
    [Test]
    public void ResumeAbsentAfficheUnTiret()
    {
        var tile = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Integrations", "IntegrationTile.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(tile, Does.Not.Contain("Counts ?? new"), "un résumé absent ne devient pas des compteurs à zéro");
            Assert.That(Regex.IsMatch(tile, @"@if \(Counts is null\)\s*\{\s*<span class=""itile-figure muted""[^>]*><span class=""itile-value"">—</span>"), Is.True,
                "sans résumé : un tiret");
        });
    }
}
