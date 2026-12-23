using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Large preview of a theme: it is drawn with the tokens of the theme itself (<see cref="ThemePreviewDto.Tokens" />), the value of
///     the interface without a theme for those it does not set, its single rounding and its sober style.
/// </summary>
[TestFixture]
public sealed class ThemePreviewTests
{
    private static ThemeManifest Theme(IReadOnlyDictionary<string, string> light, int? radius = null, bool sober = false) =>
        new() { Name = "Acme", Radius = radius, Sober = sober, Light = light, Dark = light };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Preview_WhenRadiusAndStyleGiven_ShouldCarryThem", Preview_WhenRadiusAndStyleGiven_ShouldCarryThem),
            ("Preview_WhenNoTokenSet_ShouldCarryOnlyValuesFoundInTheInterfaceStylesheet", Preview_WhenNoTokenSet_ShouldCarryOnlyValuesFoundInTheInterfaceStylesheet),
            ("Preview_WhenThemeSetsATokenAndNotAnother_ShouldKeepItsValueAndTakeTheInterfaceOneOtherwise", Preview_WhenThemeSetsATokenAndNotAnother_ShouldKeepItsValueAndTakeTheInterfaceOneOtherwise),
            ("Preview_WhenAValueIsNotAColor_ShouldIgnoreItAndKeepTheInterfaceValue", Preview_WhenAValueIsNotAColor_ShouldIgnoreItAndKeepTheInterfaceValue),
            ("Preview_WhenEveryThemeShown_ShouldOnlyCarryTokensTheThemeFormatAllows", Preview_WhenEveryThemeShown_ShouldOnlyCarryTokensTheThemeFormatAllows));

        void Preview_WhenRadiusAndStyleGiven_ShouldCarryThem()
        {
            var plain = ThemeTokens.Preview(Theme(new Dictionary<string, string>()), dark: false);
            var round = ThemeTokens.Preview(Theme(new Dictionary<string, string>(), radius: 24), dark: true);
            var wilco = ThemeTokens.Preview(BuiltInThemes.Base, dark: false);

            Assert.Multiple(() =>
            {
                Assert.That(plain.ThemeRadius, Is.EqualTo(18), "sans valeur : l'arrondi de l'interface");
                Assert.That(plain.Sober, Is.False);
                Assert.That(round.ThemeRadius, Is.EqualTo(24));
                Assert.That(wilco.ThemeRadius, Is.EqualTo(0));
                Assert.That(wilco.Sober, Is.True);
            });
        }

        void Preview_WhenNoTokenSet_ShouldCarryOnlyValuesFoundInTheInterfaceStylesheet()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "theme.css"));
            var missing = new List<string>();
            foreach (var dark in new[] { false, true })
            {
                foreach (var (token, value) in ThemeTokens.Preview(Theme(new Dictionary<string, string>()), dark).Tokens)
                {
                    if (!Regex.IsMatch(css, $@"--{Regex.Escape(token)}:\s*{Regex.Escape(value)}\s*;"))
                        missing.Add($"{(dark ? "sombre" : "clair")} --{token}: {value}");
                }
            }

            Assert.That(missing, Is.Empty, "valeur de repli recopiée qui n'est plus dans theme.css : la remettre à jour dans ThemeTokens");
        }

        void Preview_WhenThemeSetsATokenAndNotAnother_ShouldKeepItsValueAndTakeTheInterfaceOneOtherwise()
        {
            var preview = ThemeTokens.Preview(Theme(new Dictionary<string, string> { ["primary"] = "#7C3AED", ["bg-card"] = " #FFFFFF " }), dark: false);

            Assert.Multiple(() =>
            {
                Assert.That(preview.Tokens["primary"], Is.EqualTo("#7C3AED"), "valeur du thème");
                Assert.That(preview.Tokens["bg-card"], Is.EqualTo("#FFFFFF"), "valeur nettoyée");
                Assert.That(preview.Tokens["sidebar-text"], Is.EqualTo("#B8C2CF"), "jeton non réglé : valeur de l'interface sans thème");
                Assert.That(preview.Tokens.ContainsKey("success-bg"), Is.False, "ni l'un ni l'autre : absent, la feuille de l'aperçu a son repli");
            });
        }

        void Preview_WhenAValueIsNotAColor_ShouldIgnoreItAndKeepTheInterfaceValue()
        {
            var preview = ThemeTokens.Preview(Theme(new Dictionary<string, string> { ["primary"] = "url(http://x/y)", ["text-primary"] = "red;}body{x:y" }), dark: false);

            Assert.Multiple(() =>
            {
                Assert.That(preview.Tokens["primary"], Is.EqualTo("#BF551C"));
                Assert.That(preview.Tokens["text-primary"], Is.EqualTo("#0E1A2B"));
                Assert.That(preview.Tokens.Values, Has.None.Contain("url(").And.None.Contain("}"));
            });
        }

        void Preview_WhenEveryThemeShown_ShouldOnlyCarryTokensTheThemeFormatAllows()
        {
            foreach (var manifest in new[] { BuiltInThemes.Base, Theme(new Dictionary<string, string>()) })
            foreach (var dark in new[] { false, true })
            {
                var preview = ThemeTokens.Preview(manifest, dark);

                Assert.That(preview.Tokens.All(t => ThemeTokens.PreviewTokens.Contains(t.Key) && ThemeTokens.All.Contains(t.Key) && ThemeTokens.IsValidValue(t.Key, t.Value)), Is.True,
                    $"{manifest.Name} {(dark ? "sombre" : "clair")}");
            }
        }
    }
}
