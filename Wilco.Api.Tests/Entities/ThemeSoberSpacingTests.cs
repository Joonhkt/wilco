using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Breathing room of the bands of the sober style: the key figure tiles touch neither the edge of their band nor that of the one above;
///     a single line under the header band (the Notes button of the VM page, inside the band, does not become a second band).
/// </summary>
[TestFixture]
public sealed class ThemeSoberSpacingTests
{
    private const string KpiBand = ":has(>.px-stat-card):not(.vm-figures,.vm-figures *)";

    private static string[] RuleLines() => ThemeSoberCss.Rules.Split('\n').Select(l => l.Trim()).ToArray();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SoberTheme_ShouldDrawASingleLineUnderTheHeaderBand", SoberTheme_ShouldDrawASingleLineUnderTheHeaderBand),
            ("SoberTheme_ShouldLeaveRoomBetweenTheHeaderBandAndTheKpis", SoberTheme_ShouldLeaveRoomBetweenTheHeaderBandAndTheKpis));

        void SoberTheme_ShouldDrawASingleLineUnderTheHeaderBand()
        {
            var bandRules = RuleLines()
                .Where(l => l.Contains("::before{content:\"\"", StringComparison.Ordinal) || l.Contains("padding-bottom:.75rem", StringComparison.Ordinal) || l.Contains(">*+*{margin-top:1.5rem}", StringComparison.Ordinal) || l.Contains("margin-top:0 !important;margin-bottom:0 !important", StringComparison.Ordinal))
                .ToArray();

            Assert.Multiple(() =>
            {
                Assert.That(bandRules, Is.Not.Empty);
                foreach (var rule in bandRules)
                    Assert.That(rule, Does.Not.Contain(".vm-head-card"), "le bouton Notes est dans .sheet-head : une seconde bande dessinerait un second trait");
            });
        }

        void SoberTheme_ShouldLeaveRoomBetweenTheHeaderBandAndTheKpis()
        {
            var rules = ThemeSoberCss.Rules;

            Assert.Multiple(() =>
            {
                Assert.That(rules, Does.Contain("html:root " + KpiBand + "{padding-block:1.5rem}"), "toute bande de tuiles : 1,5 rem au-dessus et au-dessous");
                Assert.That(rules, Does.Contain(".gbar-stack>.inv-tiles{min-height:calc(var(--gbar-h) + 3rem)}"), "Inventaire : la case garde la hauteur de la barre, plus l'air");
                Assert.That(rules, Does.Contain(".gbar-stack>.gbar-top-slot{padding-block:1.5rem}"), "la barre groupée reste dans la place des tuiles, pas sur l'air");
            });
        }
    }
}
