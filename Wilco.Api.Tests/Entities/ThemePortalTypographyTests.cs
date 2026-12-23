using Entities.Models;
using Entities.Services;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Entities;

/// <summary>Theme typography in the portal stylesheet: fonts of the .zip served by the portal, family tokens, without typography nothing more.</summary>
[TestFixture]
public sealed class ThemePortalTypographyTests
{
    private static ThemeManifest Skin(ThemeTypography? typography) =>
        new() { Name = "acme", Light = new Dictionary<string, string> { ["primary"] = "#BF551C" }, Dark = new Dictionary<string, string> { ["primary"] = "#BF551C" }, Typography = typography };

    private static ThemeTypography Typo() => new()
    {
        Body = "'Acme Sans', system-ui, sans-serif",
        Title = "'Acme Serif', Georgia, serif",
        Fonts =
        [
            new ThemeFontFace { Family = "Acme Sans", File = "fonts/sans-400.woff2" },
            new ThemeFontFace { Family = "Acme Sans", File = "fonts/sans-700.woff2", Weight = 700, UnicodeRange = "U+0000-00FF, U+0131" },
            new ThemeFontFace { Family = "Acme Serif", File = "fonts/serif.woff2" }
        ]
    };

    [Test]
    public void BuildPortal_WhenTheThemeHasTypography_ShouldWriteFontFacesAtThePortalAddressesAndTheFamilyTokens()
    {
        var css = ThemeCss.BuildPortal(Skin(Typo()), false, false, ["fonts/sans-400.woff2", "fonts/sans-700.woff2", "fonts/serif.woff2"]);
        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain("@font-face{font-family:'Acme Sans';font-style:normal;font-weight:400;font-display:swap;src:url(\"/theme-police/0\") format('woff2')}"));
            Assert.That(css, Does.Contain("url(\"/theme-police/1\") format('woff2');unicode-range:U+0000-00FF, U+0131"));
            Assert.That(css, Does.Contain("font-family:'Acme Serif'").And.Contain("url(\"/theme-police/2\")"));
            Assert.That(css, Does.Contain("--font-sans:'Acme Sans', system-ui, sans-serif").And.Contain("--font-title:'Acme Serif', Georgia, serif"));
            Assert.That(css, Does.Contain(ThemeTypographyRules.TitleRule));
            Assert.That(css, Does.Not.Contain("fonts/sans-400"), "jamais le nom du fichier du .zip dans la feuille");
            Assert.That(RegleThemePortail.CssValide(css), Is.True, "la feuille passe le contrôle du portail");
        });
    }

    [Test]
    public void BuildPortal_WhenAFontFileWasNotLoaded_ShouldSkipItsFace()
    {
        var css = ThemeCss.BuildPortal(Skin(Typo()), false, false, ["fonts/serif.woff2"]);
        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain("font-family:'Acme Serif'").And.Contain("url(\"/theme-police/0\")"));
            Assert.That(css, Does.Not.Contain("font-family:'Acme Sans'"));
            Assert.That(css, Does.Not.Contain("/theme-police/1"));
        });
    }

    [Test]
    public void BuildPortal_WhenTheThemeHasNoTypography_ShouldBeTheSameSheetAsBefore()
    {
        var plain = ThemeCss.BuildPortal(Skin(null), true, true);
        Assert.Multiple(() =>
        {
            Assert.That(ThemeCss.BuildPortal(Skin(null), true, true, ["fonts/sans-400.woff2"]), Is.EqualTo(plain));
            Assert.That(plain, Does.Not.Contain("@font-face").And.Not.Contain("font-title").And.Not.Contain("theme-police"));
        });
    }
}
