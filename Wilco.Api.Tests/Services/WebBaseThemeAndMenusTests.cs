using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Front-end base: defects common to all screens, guarded in the sources.</summary>
[TestFixture]
public sealed partial class WebBaseThemeAndMenusTests
{
    private static string Web(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. parts]));

    /// <summary>
    ///     Dark theme chosen by hand on a light system: the arrows of number fields stayed on a white background (Tools › Change
    ///     the CPU). The forced theme states its <c>color-scheme</c>, like the system theme.
    /// </summary>
    [Test]
    public void Theme_WhenChosenByHand_ShouldTellTheBrowserItsColorScheme()
    {
        var theme = Web("wwwroot", "css", "theme.css").ReplaceLineEndings("\n");

        Assert.Multiple(() =>
        {
            Assert.That(theme, Does.Contain("[data-theme=\"dark\"] {\n    color-scheme: dark;"));
            Assert.That(theme, Does.Contain("[data-theme=\"light\"] { color-scheme: light; }"));
            Assert.That(Web("wwwroot", "css", "proxmox.css"), Does.Not.Contain("filter: invert(0.8)"),
                "l'icône du calendrier suit color-scheme : l'inverser en plus la rendrait sombre sur fond sombre");
        });
    }

    /// <summary>Escape closes any menu with a clickable background, like a click beside it: "⋯" of a line and <c>.menu-backdrop</c> menus (Bulk
    /// actions of the PBS).</summary>
    [Test]
    public void Escape_WhenAMenuWithAClickAwayBackdropIsOpen_ShouldCloseBothKindsOfMenu() =>
        Assert.That(Web("wwwroot", "js", "theme.js"), Does.Contain("document.querySelectorAll('.vm-more-backdrop, .menu-backdrop')"));

    /// <summary>Double click on "CSV": two files downloaded (seen on Reports › Availability). The common button only makes one.</summary>
    [Test]
    public void CsvExport_WhenDoubleClicked_ShouldDownloadOneFile()
    {
        var button = Web("Shared", "Components", "CsvExportButton.razor");

        Assert.Multiple(() =>
        {
            Assert.That(button, Does.Contain("if (Build is null || _Busy || click.Detail > 1)"), "second clic d'un double clic ignoré");
            Assert.That(button, Does.Contain("_Busy = true;").And.Contain("finally"), "export en cours : un clic de plus est ignoré, puis le bouton revient");
        });
    }

    /// <summary>Core key without a passkey: the text names the datacenter to arm (production when there is one), like the target card.</summary>
    [Test]
    public void CoreKeyDialog_WhenPasskeysAreOff_ShouldNameTheDatacenterToArm() =>
        Assert.That(Web("Shared", "Components", "Admin", "ChangerCleCoeurDialog.razor"),
            Does.Contain("T(\"Passkeys éteintes sur ce serveur : armez {0} pour changer la clé.\", aArmer.Datacenter.Name)"));

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CssComment();

    [GeneratedRegex(@"@media\s*\(prefers-reduced-motion:\s*reduce\)\s*\{((?:[^{}]|\{[^{}]*\})*)\}")]
    private static partial Regex ReducedMotionBlock();

    [GeneratedRegex(@"([^{}]+)\{[^{}]*animation(?:-name)?\s*:[^;}]*\binfinite\b")]
    private static partial Regex EndlessAnimation();

    [GeneratedRegex(@"\.([A-Za-z0-9_-]+)")]
    private static partial Regex CssClass();

    /// <summary>
    ///     System "reduce motion": every endless animation (pulse, scrolling bar, spinner) has its
    ///     <c>prefers-reduced-motion</c> rule that stops or slows it. Without this, the "in preparation" pill pulsed anyway.
    /// </summary>
    [Test]
    public void EndlessAnimations_WhenTheSystemAsksForLessMotion_ShouldEachHaveTheirReducedRule()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var separator = Path.DirectorySeparatorChar;
        var sheets = Directory.EnumerateFiles(web, "*.css", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
                        && !f.Contains($"{separator}lib{separator}", StringComparison.Ordinal))
            .ToDictionary(f => Path.GetRelativePath(web, f).Replace('\\', '/'), f => CssComment().Replace(File.ReadAllText(f), ""));
        var reduced = sheets.Values
            .SelectMany(css => ReducedMotionBlock().Matches(css))
            .SelectMany(block => CssClass().Matches(block.Groups[1].Value))
            .Select(c => c.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        var endless = sheets
            .SelectMany(sheet => EndlessAnimation().Matches(sheet.Value).Select(m => (File: sheet.Key, Selector: m.Groups[1].Value.Trim())))
            .ToList();
        var faults = endless
            .Where(rule => !CssClass().Matches(rule.Selector).Any(c => reduced.Contains(c.Groups[1].Value)))
            .Select(rule => $"{rule.File} : {rule.Selector}")
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(endless, Has.Count.GreaterThan(8), "animations sans fin introuvables : la lecture des feuilles a changé");
            Assert.That(faults, Is.Empty, "animation sans fin sans règle @media (prefers-reduced-motion: reduce)");
        });
    }
}
