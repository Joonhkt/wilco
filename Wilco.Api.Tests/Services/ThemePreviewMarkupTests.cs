using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Theme preview: a single <c>ThemePreview</c> component, used by Settings › Interface and My account, drawn with the theme's
///     variables (no color written in its code), which follows the hovered or chosen theme before any save.
/// </summary>
[TestFixture]
public sealed class ThemePreviewMarkupTests
{
    private static readonly string[] _Component = ["Wilco.Web", "Shared", "Components", "Theme", "ThemePreview.razor"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ThemePreview_WhenDrawn_ShouldTakeEveryValueFromTheThemeVariables", ThemePreview_WhenDrawn_ShouldTakeEveryValueFromTheThemeVariables),
            ("ThemePreview_WhenShown_ShouldHaveTheThreeBlocksAndTheModeSwitch", ThemePreview_WhenShown_ShouldHaveTheThreeBlocksAndTheModeSwitch),
            ("ThemePreview_WhenUsed_ShouldBeTheSingleComponentOfBothPages", ThemePreview_WhenUsed_ShouldBeTheSingleComponentOfBothPages),
            ("Pages_WhenAThemeIsHoveredOrPicked_ShouldNotSaveBeforeValidation", Pages_WhenAThemeIsHoveredOrPicked_ShouldNotSaveBeforeValidation),
            ("ThemePreviewCss_WhenRadiusUsed_ShouldNeverFixIt", ThemePreviewCss_WhenRadiusUsed_ShouldNeverFixIt));

        void ThemePreview_WhenDrawn_ShouldTakeEveryValueFromTheThemeVariables()
        {
            var markup = Read(_Component);
            var css = Read([.. _Component[..^1], "ThemePreview.razor.css"]);

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("preview.Tokens.TryGetValue"), "les jetons viennent du thème");
                Assert.That(markup, Does.Contain("ThemeTokens.IsValidValue"), "chaque valeur est recontrôlée avant d'entrer dans l'attribut");
                Assert.That(markup, Does.Contain("ThemeTokens.PreviewTokens"));
                Assert.That(markup, Does.Contain("initial"), "un jeton absent est remis à zéro : la feuille de la page ne s'y mêle pas");
                Assert.That(css, Does.Contain("var(--primary)"));
                Assert.That(css, Does.Contain("var(--tp-r)"), "arrondi unique du thème");
                Assert.That(markup, Does.Contain("ThemeCss.PillFrom"), "pastilles rondes comme dans la feuille du thème");
                Assert.That(markup, Does.Contain("preview.Sober"), "style sobre : bandeau blanc pleine largeur");
            });
        }

        void ThemePreview_WhenShown_ShouldHaveTheThreeBlocksAndTheModeSwitch()
        {
            var markup = Read(_Component);

            Assert.Multiple(() =>
            {
                Assert.That(markup, Does.Contain("tp-side"));
                Assert.That(markup, Does.Contain("tp-head"));
                Assert.That(markup, Does.Contain("tp-figure"));
                Assert.That(markup, Does.Contain("tp-gauge"));
                Assert.That(markup, Does.Contain("tp-curve"));
                Assert.That(Regex.Count(markup, "class=\"tp-act "), Is.EqualTo(3), "trois boutons d'action");
                Assert.That(markup, Does.Contain("role=\"radiogroup\""), "bascule clair / sombre");
                Assert.That(markup, Does.Contain("themeManager.isDark"), "commence dans le mode de la page");
            });
        }

        void ThemePreview_WhenUsed_ShouldBeTheSingleComponentOfBothPages()
        {
            var settings = Read("Wilco.Web", "Pages", "Settings", "SettingsPage.razor");
            var account = Read("Wilco.Web", "Pages", "Account", "AccountPage.razor");
            var others = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && File.ReadAllText(f).Contains("class=\"tp ", StringComparison.Ordinal))
                .Select(Path.GetFileName).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(settings, Does.Contain("<ThemePreview Theme=\"shown\"/>"));
                Assert.That(account, Does.Contain("<ThemePreview Theme=\"shown\"/>"));
                Assert.That(others, Is.EqualTo(new[] { "ThemePreview.razor" }), "le mini-écran n'est dessiné qu'à un endroit");
            });
        }

        void Pages_WhenAThemeIsHoveredOrPicked_ShouldNotSaveBeforeValidation()
        {
            var settings = Read("Wilco.Web", "Pages", "Settings", "SettingsPage.razor");
            var account = Read("Wilco.Web", "Pages", "Account", "AccountPage.razor");

            Assert.Multiple(() =>
            {
                Assert.That(settings, Does.Contain("@onmouseenter=\"() => _PreviewTheme = theme.Id\""));
                Assert.That(settings, Does.Contain("_PreviewTheme ?? ThemeDraft"), "sans survol : le thème choisi dans la liste, brouillon compris");
                Assert.That(account, Does.Contain("@onclick=\"() => _PickedTheme = theme.Id\""), "cliquer une carte ne fait que la choisir");
                Assert.That(account, Does.Contain("@onclick=\"() => SetThemeAsync(toApply)\""), "l'enregistrement part du seul bouton Appliquer");
                Assert.That(Regex.Count(account, "=> SetThemeAsync\\("), Is.EqualTo(1));
            });
        }

        void ThemePreviewCss_WhenRadiusUsed_ShouldNeverFixIt()
        {
            var css = Read([.. _Component[..^1], "ThemePreview.razor.css"]);

            Assert.That(Regex.Matches(css, @"border-radius:\s*([^;]+);").Select(m => m.Groups[1].Value),
                Has.All.Matches(@"^(var\(--(tp-r|tp-pill|radius-pill)\)|50%|0)$"), "arrondi : variables du thème, 50 % ou 0");
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
