using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Skin: Entra button of the sign-in page (label, twice as tall) and single loading spinner
///     (LoadingSpinner, theme image possible): what is checked in the sources.
/// </summary>
[TestFixture]
public sealed class SkinMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LoginPage_WhenEntraButton_ShouldSayEntraIdAccountAndBeTwiceAsTall", LoginPage_WhenEntraButton_ShouldSayEntraIdAccountAndBeTwiceAsTall),
            ("LoadingSpinner_WhenRendered_ShouldUseTheSharedIndicatorThatHonoursReducedMotion", LoadingSpinner_WhenRendered_ShouldUseTheSharedIndicatorThatHonoursReducedMotion),
            ("WebSources_WhenScanned_ShouldHoldNoOtherSpinner", WebSources_WhenScanned_ShouldHoldNoOtherSpinner),
            ("Stylesheets_WhenScanned_ShouldNeverTransitionAll", Stylesheets_WhenScanned_ShouldNeverTransitionAll),
            ("Stylesheets_WhenScanned_ShouldKeepUppercaseForCodesAndBadgesOnly", Stylesheets_WhenScanned_ShouldKeepUppercaseForCodesAndBadgesOnly),
            ("Skin_WhenRead_ShouldHoldTheMotionRules", Skin_WhenRead_ShouldHoldTheMotionRules),
            ("Stylesheets_WhenBigNumbers_ShouldBeWeight600WithTabularFigures", Stylesheets_WhenBigNumbers_ShouldBeWeight600WithTabularFigures));

        void LoginPage_WhenEntraButton_ShouldSayEntraIdAccountAndBeTwiceAsTall()
        {
            var markup = Read("Wilco.Web", "Components", "LoginPage.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("button.Kind == SignInProviderKind.Entra ? T(\"Se connecter avec votre compte Entra ID\") : T(\"Se connecter avec {0}\", button.Name)"));
                Assert.That(markup, Does.Contain("<i class=\"bi @ProviderIcon(button.Kind)\" aria-hidden=\"true\"></i>@ProviderLabel(button)"), "icône gardée");
                Assert.That(css, Does.Contain(".login-provider { display: inline-flex; align-items: center; justify-content: center; gap: 0.6rem; min-height: var(--login-provider-height);"));
                Assert.That(Read("Wilco.Web", "wwwroot", "css", "theme.css"), Does.Contain("--login-provider-height: 6.75rem;"), "2 × 3,375 rem");
            });
        }

        void LoadingSpinner_WhenRendered_ShouldUseTheSharedIndicatorThatHonoursReducedMotion()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "LoadingSpinner.razor");
            var css = Read("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("<span class=\"app-spinner app-spinner-sm @AdditionalClass\""));
                Assert.That(markup, Does.Contain("as-cadran as-roulis"), "horizon artificiel : tout le cadran bascule");
                var cadran = markup.IndexOf("<g class=\"as-cadran as-roulis\">", StringComparison.Ordinal);
                var fixes = markup.IndexOf("<g class=\"as-fixes\">", StringComparison.Ordinal);
                var avion = markup.IndexOf("<g class=\"as-avion\"", StringComparison.Ordinal);
                Assert.That(cadran, Is.GreaterThanOrEqualTo(0));
                Assert.That(fixes, Is.GreaterThan(cadran), "les trois traits du bord viennent après le cadran");
                Assert.That(avion, Is.GreaterThan(fixes), "l'avion vient après les traits");
                var rocking = markup[cadran..fixes];
                Assert.That(Regex.Count(rocking, "<g[ >]"), Is.EqualTo(Regex.Count(rocking, "</g>")), "le cadran est un groupe fermé : traits et avion sont hors du groupe qui bascule");
                Assert.That(rocking, Does.Not.Contain("as-avion").And.Not.Contain("as-fixes"));
                Assert.That(Regex.Matches(markup, "<g class=\"as-fixes\">.*?</g>", RegexOptions.Singleline).Single().Value, Does.Contain("x1=\"3.4\"").And.Contain("x1=\"56.4\"").And.Contain("y1=\"56.4\""), "traits à gauche, à droite et en bas, dans le bord du disque");
                Assert.That(markup, Does.Contain("viewBox=\"0 0 64 64\""), "le disque seul, sans anneau");
                Assert.That(markup, Does.Contain("class=\"as-echelle\"").And.Contain("class=\"as-horizon\"").And.Contain("class=\"as-repere\""), "échelle, horizon et repère du modèle");
                Assert.That(markup, Does.Not.Contain("as-graduations"), "plus de graduations hors du disque");
                Assert.That(markup, Does.Contain("<span class=\"app-spinner @AdditionalClass\" role=\"status\">@Horizon<span class=\"visually-hidden\">@Message</span></span>"));
                Assert.That(Read("Wilco.Web", "Shared", "Components", "SectionLoad.razor"), Does.Contain("<LoadingSpinner/>"));
                Assert.That(css, Does.Contain("@media (prefers-reduced-motion: reduce) {\n    .app-spinner, .app-spinner .as-roulis, .app-spinner .as-tangage { animation: none !important; }"));
                Assert.That(css, Does.Contain(".app-spinner .as-fixes { stroke: var(--spinner-plane)").And.Contain(".app-spinner .as-horizon { stroke: var(--spinner-horizon)").And.Contain("@keyframes app-spinner-tangage"));
            });
        }

        void WebSources_WhenScanned_ShouldHoldNoOtherSpinner()
        {
            var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
            var offenders = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".css", StringComparison.Ordinal))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                            && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Where(f => File.ReadAllText(f).Contains("spinner-border", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(web, f))
                .ToList();

            Assert.That(offenders, Is.Empty, "un seul indicateur : <LoadingSpinner/> (image du thème possible)");
        }
    }

    // Kept capitals: a code or a badge by construction, never a label or a table title.
    private static readonly string[] _UppercaseAllowed =
    [
        ".text-uppercase", ".cd-country", ".nv-tag", ".brand-edition", ".tp-crumb", ".login-kicker", ".fl-pv-k",
    ];

    private static IEnumerable<string> Stylesheets() => new[] { "Wilco.Web", "Wilco.Portail" }
        .SelectMany(project => Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), project), "*.css", SearchOption.AllDirectories))
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static void Stylesheets_WhenScanned_ShouldNeverTransitionAll()
    {
        var offenders = Stylesheets()
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"transition\s*:\s*all\b"))
            .Select(f => Path.GetRelativePath(RepositoryRoot(), f))
            .ToList();

        Assert.That(offenders, Is.Empty, "des propriétés nommées (jetons --ease-out et --dur-*), jamais transition: all");
    }

    private static void Stylesheets_WhenScanned_ShouldKeepUppercaseForCodesAndBadgesOnly()
    {
        var offenders = new List<string>();
        foreach (var file in Stylesheets())
        {
            foreach (Match rule in Regex.Matches(File.ReadAllText(file), @"([^{}]+)\{([^{}]*)\}"))
            {
                if (!Regex.IsMatch(rule.Groups[2].Value, @"text-transform\s*:\s*uppercase"))
                    continue;

                var selector = string.Join(' ', rule.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (!_UppercaseAllowed.Any(a => selector.EndsWith(a, StringComparison.Ordinal)))
                    offenders.Add($"{Path.GetFileName(file)} : {selector}");
            }
        }

        Assert.That(offenders, Is.Empty, "casse de phrase, pas de capitales espacées (liste des capitales gardées : _UppercaseAllowed)");
    }

    private static void Skin_WhenRead_ShouldHoldTheMotionRules()
    {
        var skin = Read("Wilco.Web", "wwwroot", "css", "skin.css");
        var theme = Read("Wilco.Web", "wwwroot", "css", "theme.css");

        Assert.Multiple(() =>
        {
            Assert.That(theme, Does.Contain("--ease-out: cubic-bezier(0.23, 1, 0.32, 1);").And.Contain("--dur-fast: 150ms;").And.Contain("--dur-base: 200ms;"), "jetons de mouvement");
            Assert.That(skin, Does.Contain("@media (prefers-reduced-motion: reduce) {\n    *:not(.app-spinner)"), "mouvement réduit global, sauf l'indicateur de chargement");
            Assert.That(skin, Does.Contain(":focus-visible { transition-duration: 0s !important; }"), "contour de focus immédiat");
            Assert.That(skin, Does.Contain("a.infra-pill:active { transform: scale(0.97); }"), "bouton pressé");
            Assert.That(skin, Does.Contain("button.arm-toggle:active:not(:disabled),"), "la pastille « Armé » s'enfonce aussi");
            Assert.That(skin, Does.Contain("button.na-small:active:not(:disabled),"), "le bouton « Shell » s'enfonce aussi");
            Assert.That(skin, Does.Contain("button.na-small,\nbutton.inv-view-pill,\n.stats-seg button,\nbutton.select-btn,\na.infra-pill { transition"), "et prend la même transition");
            Assert.That(skin, Does.Contain(".stats-seg button:active:not(:disabled),"), "les pastilles de période des stats s'enfoncent aussi");
            Assert.That(Read("Wilco.Web", "Pages", "Vms", "GuestFlowTile.razor.css"), Does.Match(@"\.flow-value strong \{[^}]*font-variant-numeric: tabular-nums"), "débit des tuiles Réseau et Disques en chiffres tabulaires");
            Assert.That(Regex.IsMatch(skin, @"transform:\s*scale\(0\)"), Is.False, "jamais scale(0) à l'ouverture");
            Assert.That(Read("Wilco.Portail", "Ressources", "portail.css"), Does.Contain("@media (prefers-reduced-motion: reduce) {\n    *:not(.app-spinner)"), "mouvement réduit du portail");
        });
    }

    // Big figures: weight 600 and tabular figures, never 700 (titles stay off the list: they are texts).
    private static readonly string[] _BigNumbers =
    [
        ".dcs-kpi-value", ".rpt-big", ".rpt-bk-big", ".health-count-text strong", ".health-ring-center", ".ceph-figure-value", ".ceph-alert-count",
        ".pbs-figure-value", ".lg-tile-n", ".hg-value", ".ring-value", ".usage-ring-value", ".ut-num", ".wall-clock", ".wall-counts strong", ".wall-count",
        ".dash-hero-value", ".kf-text strong", ".rt-big", ".csz-big", ".iso-tile strong", ".stats-current", ".bj-counter b", ".flow-value strong",
    ];

    private static void Stylesheets_WhenBigNumbers_ShouldBeWeight600WithTabularFigures()
    {
        var offenders = new List<string>();
        foreach (var file in Stylesheets())
        {
            foreach (Match rule in Regex.Matches(File.ReadAllText(file), @"([^{}]+)\{([^{}]*)\}"))
            {
                var selector = string.Join(' ', rule.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var body = rule.Groups[2].Value;
                var isBig = _BigNumbers.Any(b => selector.EndsWith(b, StringComparison.Ordinal))
                            || body.Contains("var(--tile-figure-size)", StringComparison.Ordinal);
                if (!isBig || !Regex.IsMatch(body, @"font-weight\s*:\s*(700|800|900|bold)|font-size\s*:\s*var\(--tile-figure-size\)"))
                    continue;

                var ok = Regex.IsMatch(body, @"font-weight\s*:\s*600") && body.Contains("tabular-nums", StringComparison.Ordinal);
                if (!ok)
                    offenders.Add($"{Path.GetFileName(file)} : {selector}");
            }
        }

        Assert.That(offenders, Is.Empty, "grands chiffres : font-weight 600 et font-variant-numeric: tabular-nums");
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).Replace("\r\n", "\n", StringComparison.Ordinal);
}
