using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "wilco" base theme (the only theme shipped): that of a new installation (open source, sign-in
///     page) keeps the plane logo; palette of the wilco theme: navy sidebar, orange accent (main buttons,
///     active tab, links, active icon), through the theme tokens; wilco does not change. A chosen theme that no longer exists falls back to the base theme.
/// </summary>
[TestFixture]
public sealed class BaseThemeTests
{
    private static string Url(string name) => "/theme-fichier/acme/" + name;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Base_WhenRead_ShouldUseTheOrangeOnANavySidebar", Base_WhenRead_ShouldUseTheOrangeOnANavySidebar),
            ("BuiltIn_WhenListed_ShouldHoldOnlyTheBaseTheme", BuiltIn_WhenListed_ShouldHoldOnlyTheBaseTheme),
            ("BaseZip_WhenRead_ShouldBeTheBaseTheme", BaseZip_WhenRead_ShouldBeTheBaseTheme),
            ("Build_WhenBase_ShouldKeepThePlaneLogoAndTheSoberStyle", Build_WhenBase_ShouldKeepThePlaneLogoAndTheSoberStyle),
            ("Existing_WhenRemovedTheme_ShouldFallBackToTheBase", () => Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists("theme-retire", null, "wilco")),
            ("Existing_WhenRemovedTheme_ShouldFallBackToTheGivenFallback", () => Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists("theme-retire", "x", "x")),
            ("Existing_WhenBase_ShouldKeepIt", () => Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists("wilco", null, "wilco")),
            ("Existing_WhenImported_ShouldKeepIt", () => Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists("wilco", null, "wilco")),
            ("Existing_WhenNone_ShouldFallBackToTheBase", () => Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists(null, null, "wilco")),
            ("Existing_WhenChosenThemeRemovedAndNoFallback_ShouldGiveNull", Existing_WhenChosenThemeRemovedAndNoFallback_ShouldGiveNull));

        void Base_WhenRead_ShouldUseTheOrangeOnANavySidebar()
        {
            var light = BuiltInThemes.Base.Light;
            var dark = BuiltInThemes.Base.Dark;

            Assert.Multiple(() =>
            {
                Assert.That((light["primary-fill"], light["on-primary"]), Is.EqualTo(("#BF551C", "#FFFFFF")), "bouton principal orange, texte blanc");
                Assert.That((dark["primary-fill"], dark["on-primary"]), Is.EqualTo(("#BF551C", "#FFFFFF")), "même bouton en sombre");
                Assert.That((light["sidebar-bg"], dark["sidebar-bg"]), Is.EqualTo(("#0E1A2B", "#0A1422")), "barre marine en clair, nuit en sombre");
                Assert.That(light["sidebar-active-bg"], Does.StartWith("rgba(255,255,255"), "entrée active en bloc éclairci");
                Assert.That((light["sidebar-accent"], dark["primary"]), Is.EqualTo(("#D96C35", "#E8895A")), "accent orange sur le marine et en sombre");
                Assert.That(light["bg-primary"], Is.EqualTo("#F1F4F8"), "page papier");
                Assert.That(BuiltInThemes.Base.Radius, Is.EqualTo(0));
                Assert.That(BuiltInThemes.Base.Sober, Is.True);
            });
        }

        void BuiltIn_WhenListed_ShouldHoldOnlyTheBaseTheme()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BuiltInThemes.All.Select(b => b.Id), Is.EqualTo(new[] { ThemeTokens.BaseId }));
                Assert.That(BuiltInThemes.IsBuiltIn("wilco"), Is.True);
                Assert.That(BuiltInThemes.IsBuiltIn("theme-retire"), Is.False, "un thème qui n'existe pas n'est pas livré");
                Assert.That(BuiltInThemes.IsBuiltIn("ancien"), Is.False);
                Assert.That(ThemeTokens.Slug(BuiltInThemes.Base.Name), Is.EqualTo(ThemeTokens.BaseId), "le nom du thème donne son identifiant");
                Assert.That(InterfaceSettings.Theme.Default, Is.EqualTo(ThemeTokens.BaseId), "sans choix, le thème de base");
                Assert.That(BuiltInThemes.Base.Name, Is.EqualTo("wilco"), "le nom du thème s'écrit en minuscules");
                Assert.That(MailPalette.From(BuiltInThemes.Base).Accent, Is.EqualTo("#BF551C"), "boutons des mails à l'orange");
            });
        }

        void BaseZip_WhenRead_ShouldBeTheBaseTheme()
        {
            var reading = ThemePackage.Read(File.ReadAllBytes(Path.Combine(RepositoryRoot(), "themes", "wilco.zip")), 5 * 1024 * 1024);

            Assert.Multiple(() =>
            {
                Assert.That(reading.Error, Is.Null);
                Assert.That(reading.Manifest!.Name, Is.EqualTo(BuiltInThemes.Base.Name));
                Assert.That(reading.Manifest.Sober, Is.True);
                Assert.That(reading.Manifest.Light, Is.EquivalentTo(BuiltInThemes.Base.Light), "wilco.zip à refaire (téléchargement du thème wilco)");
                Assert.That(reading.Manifest.Dark, Is.EquivalentTo(BuiltInThemes.Base.Dark));
            });
        }

        void Build_WhenBase_ShouldKeepThePlaneLogoAndTheSoberStyle()
        {
            var baseCss = ThemeCss.Build(BuiltInThemes.Base, Url);

            Assert.Multiple(() =>
            {
                Assert.That(baseCss, Does.Not.Contain(".sidebar-logo{content:"), "le logo de l'avion n'est pas remplacé");
                Assert.That(baseCss, Does.Contain("html:root body{font-family:var(--font-sans)"), "style sobre");
                Assert.That(baseCss, Does.Not.Contain(".nav-section span"), "titres de section du menu en casse normale, sans capitales espacées");
            });
        }

        void Existing_WhenIdGiven_ShouldKeepItOnlyIfTheThemeExists(string? id, string? fallback, string expected)
        {
            var result = fallback is null ? BuiltInThemes.Existing(id, ["wilco"]) : BuiltInThemes.Existing(id, ["wilco"], fallback);

            Assert.That(result, Is.EqualTo(expected));
        }

        void Existing_WhenChosenThemeRemovedAndNoFallback_ShouldGiveNull() =>
            Assert.That(BuiltInThemes.Existing("theme-retire", ["wilco"], null), Is.Null, "pas de choix : on suit le thème par défaut");
    }
}
