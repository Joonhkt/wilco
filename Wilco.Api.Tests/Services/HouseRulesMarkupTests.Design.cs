using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A same action looks the same everywhere. Guards on the sources: a single CSV export button,
///     a single square for Refresh and "⋯", fixed card grids in Tools, action colors given by the verb, a single
///     empty state model, no edging under help headings, contrast in dark mode.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    /// <summary>Hand-made empty state classes ("*-empty", "*-none" on an element): the number can only go down, use EmptyState.</summary>
    private const int AdHocEmptyClassesMax = 159;

    [GeneratedRegex(@"class=""[^""]*\b[a-z0-9]+-(?:empty|none)\b")]
    private static partial Regex AdHocEmptyClass();

    [GeneratedRegex(@"(?<![-\w])(?:min-)?(?:width|height)\s*:[^;]*\b\d+px\b")]
    private static partial Regex PixelSize();

    [Test]
    public void CsvExport_WhenMarkupScanned_ShouldUseTheSingleCsvExportButton()
    {
        var component = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "CsvExportButton.razor"));
        var faults = new List<string>();
        foreach (var file in WebFiles(".razor").Where(f => !f.EndsWith("CsvExportButton.razor", StringComparison.Ordinal)))
        {
            var text = Razor(file);
            if (text.Contains("csv-export-btn", StringComparison.Ordinal) && !text.Contains("csv-export-icon", StringComparison.Ordinal))
                faults.Add($"{WebRelative(file)} : bouton CSV maison (classe csv-export-btn sans csv-export-icon)");
            if (text.Contains("IconOnly=\"true\"", StringComparison.Ordinal) && text.Contains("<CsvExportButton", StringComparison.Ordinal)
                && Regex.IsMatch(text, @"<CsvExportButton[^>]*IconOnly"))
                faults.Add($"{WebRelative(file)} : CsvExportButton IconOnly (le bouton est toujours l'icône)");
            if (text.Contains("> Export CSV", StringComparison.Ordinal) || text.Contains("Datastores CSV", StringComparison.Ordinal))
                faults.Add($"{WebRelative(file)} : bouton texte d'export CSV");
        }

        Assert.Multiple(() =>
        {
            Assert.That(component, Does.Contain("csv-export-icon").And.Not.Contain("IconOnly"), "CsvExportButton n'a qu'un aspect, l'icône");
            Assert.That(faults, Is.Empty, "l'export CSV est le composant CsvExportButton partout\n" + string.Join("\n", faults));
        });
    }

    [Test]
    public void HeaderIconButtons_WhenStylesheetsScanned_ShouldTakeTheirSizeFromTheSharedToken()
    {
        var faults = new List<string>();
        foreach (var file in WebFiles(".css"))
        {
            foreach (var (selector, body) in CssRules(file))
            {
                var buttons = selector.Split(',').Select(s => s.Trim()).Where(s => Regex.IsMatch(s, @"\.(?:refresh-btn|page-more-btn|endpoint-menu-btn)\b(?!-)")).ToList();
                if (buttons.Count == 0 || !PixelSize().IsMatch(body))
                    continue;
                faults.Add($"{WebRelative(file)} | {selector}");
            }
        }

        var skin = File.ReadAllText(WebFiles(".css").Single(f => f.EndsWith("skin.css", StringComparison.Ordinal)));
        Assert.Multiple(() =>
        {
            Assert.That(skin, Does.Contain("--btn-icon-h-page"), "tour design D2/D3 : un jeton pour le carré d'icône d'un en-tête");
            Assert.That(faults, Is.Empty, "tour design D2/D3 : Rafraîchir et « ⋯ » prennent var(--btn-icon-h-page), jamais une taille en px\n" + string.Join("\n", faults));
        });
    }

    [Test]
    public void ToolsReports_WhenScanned_ShouldUseTheFixedTileGrid()
    {
        var page = Source("Wilco.Web", "Pages", "Tools", "ToolsPage.razor");
        var css = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "ToolsPage.razor.css"));
        var grids = Regex.Matches(page, @"class=""tools-report-grid([^""]*)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(grids, Is.Not.Empty);
            Assert.That(grids, Has.All.Contain("tile-grid"), "les cartes Rapports sont dans .tile-grid, jamais étirées");
            Assert.That(css, Does.Not.Contain("repeat(3, minmax(0, 1fr))"), "plus de grille étirée dans Outils");
        });
    }

    [Test]
    public void CephOsdActions_WhenScanned_ShouldTakeTheTonesOfTheirVerbs()
    {
        var code = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Ceph", "CephPage.razor.cs"));
        var start = code.IndexOf("OsdActionCss", StringComparison.Ordinal);
        var body = code.Substring(start, 500);
        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain("ActionTone.Neutral"), "Redémarrer, Arrêter, Démarrer d'un OSD ont leur couleur d'action");
            Assert.That(body, Does.Contain("ActionTone.Green").And.Contain("ActionTone.Yellow").And.Contain("ActionTone.Red"));
        });
    }

    [Test]
    public void EmptyStates_WhenMarkupScanned_ShouldNotGrowAdHocClasses()
    {
        var count = WebFiles(".razor").Sum(f => AdHocEmptyClass().Count(Razor(f)));
        Assert.That(count, Is.LessThanOrEqualTo(AdHocEmptyClassesMax),
            "un état vide = le composant EmptyState (icône, texte, raison), pas une classe *-empty / *-none de plus ; baisser AdHocEmptyClassesMax quand on en convertit");
    }

    [Test]
    public void HelpHeadings_WhenStylesheetScanned_ShouldHaveNoRuleUnderTheTitles()
    {
        var css = File.ReadAllText(WebFiles(".css").Single(f => f.EndsWith("proxmox.css", StringComparison.Ordinal)));
        Assert.That(css, Does.Not.Match(@"\.help-content h2\s*\{[^}]*border-bottom"), "pas de trait sous les h2 de l'aide");
    }

    [Test]
    public void CriticalRiskText_WhenThemeScanned_ShouldBeLightenedInDark()
    {
        var theme = File.ReadAllText(WebFiles(".css").Single(f => f.EndsWith("theme.css", StringComparison.Ordinal)));
        var vulnerabilities = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", "VulnerabilitiesReport.razor.css"));
        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(theme, @"--risk-critical-fg\s*:"), Is.EqualTo(3), "texte critique défini en clair et dans les deux blocs sombres");
            Assert.That(vulnerabilities, Does.Not.Match(@"color:\s*var\(--risk-critical-bg\)"), "un fond de pastille n'est pas une couleur de texte");
        });
    }
}
