using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Stylesheet of a theme: light and dark tokens according to the choice and the system preference, single rounding (--radius),
///     round shapes hidden without a background, image of a background and logo through the given address; identifier, colors and previews.
/// </summary>
[TestFixture]
public sealed class ThemeCssTests
{
    private static string Url(string name) => "/theme-fichier/acme/" + name;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenBase_ShouldSetBothModesAndSetTheSingleRadiusAtZero", Build_WhenBase_ShouldSetBothModesAndSetTheSingleRadiusAtZero),
            ("Build_WhenShapesImageAndLogo_ShouldKeepShapesSetImageAndLogo", Build_WhenShapesImageAndLogo_ShouldKeepShapesSetImageAndLogo),
            ("Build_WhenSober_ShouldAddTheSoberRulesOnlyForThatTheme", Build_WhenSober_ShouldAddTheSoberRulesOnlyForThatTheme),
            ("Build_WhenAnOlderThemeHasNoStyleTokens_ShouldKeepTheOldLook", Build_WhenAnOlderThemeHasNoStyleTokens_ShouldKeepTheOldLook),
            ("Build_WhenStyleTokensAreSet_ShouldWriteThemOnceForBothModesAndFillTheFields", Build_WhenStyleTokensAreSet_ShouldWriteThemOnceForBothModesAndFillTheFields),
            ("IsValidValue_WhenStyleToken_ShouldAcceptOnlyItsSmallGrammar", IsValidValue_WhenStyleToken_ShouldAcceptOnlyItsSmallGrammar),
            ("MailPalette_WhenThemeHasOnlyAnSvgLogo_ShouldShowTheNameAsText", MailPalette_WhenThemeHasOnlyAnSvgLogo_ShouldShowTheNameAsText),
            ("MailPalette_WhenThemeHasLogoAndFont_ShouldCarryThemBothIntoTheMailLayout", MailPalette_WhenThemeHasLogoAndFont_ShouldCarryThemBothIntoTheMailLayout),
            ("Build_WhenTheSignInHasAnImage_ShouldReplaceTheDrawing", Build_WhenTheSignInHasAnImage_ShouldReplaceTheDrawing),
            ("Build_WhenSpinnerGiven_ShouldDrawItOnTheSharedIndicatorOnly", Build_WhenSpinnerGiven_ShouldDrawItOnTheSharedIndicatorOnly),
            ("Build_WhenSkinGivesSpinnerColors_ShouldUseThemAsTheyAre", Build_WhenSkinGivesSpinnerColors_ShouldUseThemAsTheyAre),
            ("Build_WhenSkinHasNoSpinnerColors_ShouldDeriveThemFromItsOwnPrimaryAndAccent", Build_WhenSkinHasNoSpinnerColors_ShouldDeriveThemFromItsOwnPrimaryAndAccent),
            ("Build_WhenBaseWilco_ShouldDeriveNothingAndKeepThemeCssColors", Build_WhenBaseWilco_ShouldDeriveNothingAndKeepThemeCssColors),
            ("BuildPortal_WhenSkinHasNoSpinnerColors_ShouldDeriveThemToo", BuildPortal_WhenSkinHasNoSpinnerColors_ShouldDeriveThemToo),
            ("Complete_WhenPrimaryUnreadable_ShouldLeaveTokensUntouched", Complete_WhenPrimaryUnreadable_ShouldLeaveTokensUntouched),
            ("SpinnerMotion_WhenSkinOrSettingChooses_ShouldWriteThatMotion", SpinnerMotion_WhenSkinOrSettingChooses_ShouldWriteThatMotion),
            ("SpinnerMotion_WhenNothingChosen_ShouldWriteNothingForTheHorizon", SpinnerMotion_WhenNothingChosen_ShouldWriteNothingForTheHorizon),
            ("SoberRules_WhenAKpiTileIsDrawn_ShouldFrameItInsteadOfLettingItFloatOnTheBand", SoberRules_WhenAKpiTileIsDrawn_ShouldFrameItInsteadOfLettingItFloatOnTheBand),
            ("SoberRules_WhenSheetTabs_ShouldDrawAThinFrameAndFillTheActiveOneWithTheAccent", SoberRules_WhenSheetTabs_ShouldDrawAThinFrameAndFillTheActiveOneWithTheAccent),
            ("Preview_WhenBase_ShouldUseItsColorsAndNoShapes", Preview_WhenBase_ShouldUseItsColorsAndNoShapes),
            ("SoberRules_WhenRead_ShouldKeepToThemeTokensAndNeverSetARadius", SoberRules_WhenRead_ShouldKeepToThemeTokensAndNeverSetARadius),
            ("MailPalette_WhenThemeAndClassicTemplate_ShouldRecolorTheBrandColors", MailPalette_WhenThemeAndClassicTemplate_ShouldRecolorTheBrandColors),
            ("Build_WhenAValueIsNotAColor_ShouldLeaveItOut", Build_WhenAValueIsNotAColor_ShouldLeaveItOut),
            ("SoberRules_WhenAHeadHoldsAnOpenMenu_ShouldRaiseThatHeadAboveTheCardsAndTheStickyTabsBelow", SoberRules_WhenAHeadHoldsAnOpenMenu_ShouldRaiseThatHeadAboveTheCardsAndTheStickyTabsBelow),
            ("""Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius (4, "4px")""", () => Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius(4, "4px")),
            ("""Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius (10, "10px")""", () => Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius(10, "10px")),
            ("""Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius (14, "999px")""", () => Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius(14, "999px")),
            ("""Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius (18, "999px")""", () => Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius(18, "999px")),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("'Segoe UI', system-ui, -apple-system, Roboto, sans-serif", true)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("'Segoe UI', system-ui, -apple-system, Roboto, sans-serif", true)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("'Cascadia Code', ui-monospace, monospace", true)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("'Cascadia Code', ui-monospace, monospace", true)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("Arial", true)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("Arial", true)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("'Segoe UI'; color:red", false)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("'Segoe UI'; color:red", false)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("url(x)", false)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("url(x)", false)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("a}b{", false)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("a}b{", false)),
            ("""IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames ("", false)""", () => IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames("", false)),
            ("Build_WhenNoRadius_ShouldLeaveTheInterfaceRadius", Build_WhenNoRadius_ShouldLeaveTheInterfaceRadius),
            ("""Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens ("Acme Corp", "acme-corp")""", () => Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens("Acme Corp", "acme-corp")),
            ("""Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens ("Thème Été 2026", "theme-ete-2026")""", () => Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens("Thème Été 2026", "theme-ete-2026")),
            ("""Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens ("  wilco!  ", "wilco")""", () => Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens("  wilco!  ", "wilco")),
            ("""Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens ("<>{}", "")""", () => Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens("<>{}", "")),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("#C0612A", true)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("#C0612A", true)),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("rgba(27,35,48,.04)", true)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("rgba(27,35,48,.04)", true)),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("transparent", true)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("transparent", true)),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("red", false)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("red", false)),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("#12345", false)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("#12345", false)),
            ("""IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent ("url(x)", false)""", () => IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent("url(x)", false)),
            ("""IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows ("none", true)""", () => IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows("none", true)),
            ("""IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows ("0 1px 2px rgba(27, 35, 48, 0.05), 0 2px 10px rgba(27, 35, 48, 0.03)", true)""", () => IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows("0 1px 2px rgba(27, 35, 48, 0.05), 0 2px 10px rgba(27, 35, 48, 0.03)", true)),
            ("""IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows ("0 1px 2px url(x)", false)""", () => IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows("0 1px 2px url(x)", false)));

        void Build_WhenBase_ShouldSetBothModesAndSetTheSingleRadiusAtZero()
        {
            var css = ThemeCss.Build(BuiltInThemes.Base, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain("@media (prefers-color-scheme: light) { :root:not([data-theme=\"dark\"]){"));
                Assert.That(css, Does.Contain(":root[data-theme=\"dark\"]{"));
                Assert.That(css, Does.Contain("--primary:#BF551C;"));
                Assert.That(css, Does.Contain("--primary:#E8895A;"));
                Assert.That(css, Does.Contain("--thm-data:#3E5F86;"));
                Assert.That(css, Does.Contain(":root[data-theme=\"dark\"] .dcmap{--dcmap-site-bg:#0A1422 !important;"));
                Assert.That(css, Does.Contain(":root:root{--radius:0px;--radius-pill:0px}"));
                Assert.That(css, Does.Contain("--switch-knob-on:url(\"data:image/svg+xml,%3csvg xmlns='http://www.w3.org/2000/svg' viewBox='-4 -4 8 8'%3e%3crect x='-3' y='-3' width='6' height='6' rx='0'"), "pastille d'interrupteur carrée à l'arrondi 0");
                Assert.That(css, Does.Contain(".login-shape{display:none}"));
                Assert.That(css, Does.Not.Contain(".login-art"), "le dessin de la connexion reste sans image de fond");
                Assert.That(css, Does.Contain(".dcs-shape, .dcs-panel-shape, .dcs-roof-shape{display:none}"), "la bulle de la carte datacenter suit le fond de la page");
                Assert.That(css, Does.Contain("--font-mono:'Cascadia Code'"), "polices du site, noms de familles seulement");
                Assert.That(css, Does.Not.Contain(".sidebar-logo{content:"), "le logo de l'avion n'est pas remplacé");
                Assert.That(css, Does.Not.Contain("url(http"));
                Assert.That(css.Count(c => c == '{'), Is.EqualTo(css.Count(c => c == '}')), "accolades équilibrées : une @media mal fermée avalerait la suite");
                Assert.That(css, Does.Contain("@media (prefers-color-scheme: dark) { :root:not([data-theme=\"light\"]){"));
            });
        }

        void Build_WhenShapesImageAndLogo_ShouldKeepShapesSetImageAndLogo()
        {
            var manifest = new ThemeManifest
            {
                Name = "Acme", Logo = "logo.svg",
                Backgrounds = new Dictionary<string, string> { ["login"] = "shapes", ["dashboard"] = "fonds/tdb.png" }
            };

            var css = ThemeCss.Build(manifest, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Not.Contain(".login-shape{display:none}"));
                Assert.That(css, Does.Contain(".dash-widget.dash-widget-marine{background-image:url(\"/theme-fichier/acme/fonds/tdb.png\")"));
                Assert.That(css, Does.Contain(".health-shape, .health-hero-shape{display:none}"));
                Assert.That(css, Does.Contain(".sidebar-logo, .login-logo, .login-hero-logo, .error-logo, .brand-logo{content:url(\"/theme-fichier/acme/logo.svg\")}"));
            });
        }

        void Build_WhenTheSignInHasAnImage_ShouldReplaceTheDrawing()
        {
            var css = ThemeCss.Build(new ThemeManifest { Name = "Acme", Backgrounds = new Dictionary<string, string> { ["login"] = "fonds/entree.png" } }, Url);

            Assert.That(css, Does.Contain(".login-hero{background-image:url(\"/theme-fichier/acme/fonds/entree.png\")").And.Contain(".login-art{display:none}"));
        }

        void Build_WhenSpinnerGiven_ShouldDrawItOnTheSharedIndicatorOnly()
        {
            var themed = ThemeCss.Build(BuiltInThemes.Base with { Spinner = "spinner.svg" }, path => "/f/" + path);
            var plain = ThemeCss.Build(BuiltInThemes.Base, path => "/f/" + path);

            Assert.Multiple(() =>
            {
                Assert.That(themed, Does.Contain(".app-spinner{background:url(\"/f/spinner.svg\") center/contain no-repeat}"));
                Assert.That(themed, Does.Contain(".app-spinner{animation:app-spinner-bascule 4.6s ease-in-out infinite}"), "l'image du thème bascule de 30° au plus, de moins en moins");
                Assert.That(themed, Does.Not.Contain("app-spinner-tour"), "jamais un tour complet sans le choix du thème ou du réglage");
                Assert.That(themed, Does.Contain(".app-spinner svg{display:none}"), "elle remplace l'horizon artificiel");
                Assert.That(plain, Does.Not.Contain("app-spinner"), "sans indicateur : l'horizon artificiel de l'interface");
            });
        }

        static ThemeManifest Skin(string name, Dictionary<string, string> light, Dictionary<string, string>? dark = null) =>
            new() { Name = name, Light = light, Dark = dark ?? light };

        void Build_WhenSkinGivesSpinnerColors_ShouldUseThemAsTheyAre()
        {
            var tokens = new Dictionary<string, string> { ["primary"] = "#BF551C", ["spinner-sky"] = "#112233", ["spinner-ground"] = "#445566", ["spinner-marker"] = "#778899" };
            var css = ThemeCss.Build(Skin("ancien", tokens), Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain("--spinner-sky:#112233;").And.Contain("--spinner-ground:#445566;").And.Contain("--spinner-marker:#778899;"));
                Assert.That(css, Does.Not.Contain("--spinner-sky:#BF551C"), "les couleurs du thème passent avant toute dérivation");
            });
        }

        void Build_WhenSkinHasNoSpinnerColors_ShouldDeriveThemFromItsOwnPrimaryAndAccent()
        {
            // Theme imported before the spinner-* tokens: main color only.
            var old = Skin("ancien", new() { ["primary"] = "#BF551C" }, new() { ["primary"] = "#3399FF", ["sidebar-accent"] = "#FF8800" });
            var css = ThemeCss.Build(old, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain("--spinner-sky:#BF551C;"), "ciel = couleur principale du clair");
                Assert.That(css, Does.Contain("--spinner-ground:#7C3712;"), "sol = ciel assombri de 35 %");
                Assert.That(css, Does.Contain("--spinner-marker:#FFFFFF;"), "sans accent distinct : repère blanc");
                Assert.That(css, Does.Contain("--spinner-sky:#3399FF;"), "ciel = couleur principale du sombre");
                Assert.That(css, Does.Contain("--spinner-marker:#FF8800;"), "repère = accent du thème quand il se distingue du ciel");
            });
        }

        void Build_WhenBaseWilco_ShouldDeriveNothingAndKeepThemeCssColors() =>
            Assert.That(ThemeCss.Build(BuiltInThemes.Base, Url), Does.Not.Contain("--spinner-"), "wilco garde ses couleurs de theme.css");

        void BuildPortal_WhenSkinHasNoSpinnerColors_ShouldDeriveThemToo()
        {
            var css = ThemeCss.BuildPortal(Skin("ancien", new() { ["primary"] = "rgb(191, 85, 28)" }), false, false);

            Assert.That(css, Does.Contain("--spinner-sky:#BF551C;").And.Contain("--spinner-ground:#7C3712;"));
        }

        void Complete_WhenPrimaryUnreadable_ShouldLeaveTokensUntouched()
        {
            var tokens = new Dictionary<string, string> { ["primary"] = "transparent" };

            Assert.That(ThemeSpinnerColors.Complete(Skin("acme", tokens), tokens), Is.SameAs(tokens));
        }

        void SpinnerMotion_WhenSkinOrSettingChooses_ShouldWriteThatMotion()
        {
            foreach (var (motion, expected) in new[] { ("spin", "app-spinner-tour 1.4s linear infinite"), ("still", ".app-spinner,.app-spinner .as-roulis,.app-spinner .as-tangage{animation:none}") })
            {
                var bySkin = ThemeCss.Build(BuiltInThemes.Base with { SpinnerMotion = motion }, path => "/f/" + path);
                var bySetting = ThemeCss.SpinnerMotion(BuiltInThemes.Base, motion);
                var settingWins = ThemeCss.SpinnerMotion(BuiltInThemes.Base with { SpinnerMotion = "still" }, "roll");

                Assert.Multiple(() =>
                {
                    Assert.That(bySkin, Does.Contain(expected), "mouvement du thème (spinnerMotion)");
                    Assert.That(bySetting, Does.Contain(expected), "mouvement du réglage");
                    Assert.That(settingWins, Does.Contain("app-spinner-roulis 4.6s").And.Not.Contain("animation:none}.app-spinner .as-roulis,"), "le réglage remplace le thème");
                    Assert.That(bySetting, Does.Not.Contain("*").And.Not.Contain(">"), "la feuille passe aussi le contrôle du portail");
                });
            }
        }

        void SpinnerMotion_WhenNothingChosen_ShouldWriteNothingForTheHorizon()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ThemeCss.SpinnerMotion(BuiltInThemes.Base, null), Is.Empty, "Bascule : les règles de proxmox.css");
                Assert.That(ThemeCss.SpinnerMotion(BuiltInThemes.Base with { SpinnerMotion = "roll" }, "skin"), Is.Empty, "« Suivre le thème » : celui du thème, ici Bascule");
            });
        }

        void MailPalette_WhenThemeHasOnlyAnSvgLogo_ShouldShowTheNameAsText()
        {
            var svgOnly = BuiltInThemes.Base with { Logo = "img/logo.svg" };
            var palette = MailPalette.From(svgOnly, "acme", "v7");
            var before = MailPalette.Current;
            try
            {
                MailPalette.Set(palette);
                Assert.Multiple(() =>
                {
                    Assert.That(palette.LogoPath, Is.Null, "Gmail et Outlook n'affichent pas le SVG");
                    Assert.That(ReportMailRender.Logo("https://wilco.example/"), Is.Empty, "pas d'image cassée : le nom de l'application reste en texte");
                });
            }
            finally
            {
                MailPalette.Set(before);
            }
        }

        void MailPalette_WhenThemeHasLogoAndFont_ShouldCarryThemBothIntoTheMailLayout()
        {
            const string stack = "'Inter', 'Segoe UI', sans-serif";
            var themed = BuiltInThemes.Base with
            {
                Logo = "img/logo.svg",
                LogoMail = "img/logo-mail.png",
                Light = new Dictionary<string, string>(BuiltInThemes.Base.Light) { ["font-sans"] = stack }
            };

            var palette = MailPalette.From(themed, "acme", "v7");
            var plain = MailPalette.From(BuiltInThemes.Base, "wilco", "base");
            var before = MailPalette.Current;
            try
            {
                MailPalette.Set(palette);
                var header = ReportMailRender.Logo("https://wilco.example/");
                MailPalette.Set(plain);
                var without = ReportMailRender.Logo("https://wilco.example/");

                Assert.Multiple(() =>
                {
                    Assert.That(palette.LogoPath, Is.EqualTo("/theme-fichier/acme/img/logo-mail.png?v=v7"));
                    Assert.That(header, Does.Contain("src=\"https://wilco.example/theme-fichier/acme/img/logo-mail.png?v=v7\""), "le logo du thème est dans l'en-tête du mail");
                    Assert.That(ReportMailRender.Logo(null), Is.Empty, "sans adresse de l'application, pas d'image distante");
                    Assert.That(palette.Font, Does.StartWith("'Inter'"), "la police du mail est celle du thème");
                    Assert.That(plain.LogoPath, Is.Null);
                    Assert.That(without, Is.Empty);
                    Assert.That(plain.Font, Does.Not.Contain("Inter"), "un autre thème ne reçoit pas Inter dans ses mails");
                });
            }
            finally
            {
                MailPalette.Set(before);
            }
        }

        void Build_WhenSober_ShouldAddTheSoberRulesOnlyForThatTheme()
        {
            var sober = ThemeCss.Build(BuiltInThemes.Base, Url);
            var plain = ThemeCss.Build(new ThemeManifest { Name = "X", Radius = 10, Light = BuiltInThemes.Base.Light, Dark = BuiltInThemes.Base.Dark }, Url);

            Assert.Multiple(() =>
            {
                Assert.That(sober, Does.Contain("html:root body{font-family:var(--font-sans)"));
                Assert.That(sober, Does.Contain(".breadcrumb-row"), "le haut de page devient un bandeau blanc pleine largeur");
                Assert.That(plain, Does.Not.Contain("html:root body{font-family"), "sans le style sobre, rien de plus que les jetons");
                Assert.That(plain, Does.Not.Contain(".breadcrumb-row"));
            });
        }

        // A theme imported before the style tokens: no style variable, no filled field; the interface keeps its fallbacks.
        void Build_WhenAnOlderThemeHasNoStyleTokens_ShouldKeepTheOldLook()
        {
            var css = ThemeCss.Build(new ThemeManifest { Name = "Ancien", Radius = 10, Light = BuiltInThemes.Base.Light, Dark = BuiltInThemes.Base.Dark }, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Not.Contain("--btn-weight").And.Not.Contain("--tab-radius").And.Not.Contain("--field-placeholder-style"));
                Assert.That(css, Does.Not.Contain(ThemeCss.FieldRules.Trim()));
            });
        }

        void Build_WhenStyleTokensAreSet_ShouldWriteThemOnceForBothModesAndFillTheFields()
        {
            var light = new Dictionary<string, string>(BuiltInThemes.Base.Light, StringComparer.Ordinal)
            {
                ["btn-weight"] = "500", ["tab-radius"] = "7px", ["field-placeholder-style"] = "italic", ["field-bg"] = "#FFFFFF"
            };
            var css = ThemeCss.Build(new ThemeManifest { Name = "Portail", Radius = 18, Light = light, Dark = BuiltInThemes.Base.Dark }, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain(":root:root{--btn-weight:500;--field-placeholder-style:italic;--tab-radius:7px;}"), "un seul bloc, valable en clair comme en sombre");
                Assert.That(System.Text.RegularExpressions.Regex.Matches(css, "--btn-weight:"), Has.Count.EqualTo(1));
                Assert.That(css, Does.Contain(ThemeCss.FieldRules.Trim()), "field-bg posé : la recherche et les filtres sont pleins");
            });
        }

        void IsValidValue_WhenStyleToken_ShouldAcceptOnlyItsSmallGrammar()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ThemeTokens.IsValidValue("btn-weight", "500"), Is.True);
                Assert.That(ThemeTokens.IsValidValue("btn-weight", "bold}"), Is.False);
                Assert.That(ThemeTokens.IsValidValue("tab-radius", "7px"), Is.True);
                Assert.That(ThemeTokens.IsValidValue("tab-radius", "30px"), Is.False, "au plus MaxRadius");
                Assert.That(ThemeTokens.IsValidValue("tab-bar-radius", "1em"), Is.False);
                Assert.That(ThemeTokens.IsValidValue("field-placeholder-style", "italic"), Is.True);
                Assert.That(ThemeTokens.IsValidValue("field-placeholder-style", "oblique;color:red"), Is.False);
                Assert.That(ThemeTokens.IsValidValue("font-num", "'Inter', sans-serif"), Is.True);
            });
        }

        void SoberRules_WhenAKpiTileIsDrawn_ShouldFrameItInsteadOfLettingItFloatOnTheBand()
        {
            var rules = ThemeSoberCss.Rules;
            var frame = rules[rules.IndexOf(":is(.px-stat-card,.px-stat-button,.dcs-kpi,.health-count)", StringComparison.Ordinal)..];
            frame = frame[..frame.IndexOf('}', StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(frame, Does.Contain(":not(.vm-figures *)"), "les carrés blancs de la fiche VM gardent leur règle");
                Assert.That(frame, Does.Contain("background:var(--bg-secondary)").And.Contain("border:1px solid var(--border-color)"), "fond un peu différent de la bande, trait fin");
                Assert.That(rules, Does.Not.Contain("background:transparent;border:0;border-left:1px solid var(--border-color);padding-block:.125rem"), "plus de tuile sans cadre");
            });
        }

        void SoberRules_WhenSheetTabs_ShouldDrawAThinFrameAndFillTheActiveOneWithTheAccent()
        {
            var rules = ThemeSoberCss.Rules;

            Assert.Multiple(() =>
            {
                Assert.That(rules, Does.Contain("html:root .sheet-tabs{gap:0;padding:0;border:1px solid var(--border-color)"), "cadre fin de la couleur des bordures du thème");
                Assert.That(rules, Does.Contain("html:root .sheet-tab{background:transparent;box-shadow:none;border-left:1px solid var(--border-color)}"), "trait fin entre les boutons");
                Assert.That(rules, Does.Contain("html:root :is(.sheet-tab.active,.sheet-tab.active:hover){background:var(--primary-fill);color:var(--on-primary)"), "section active : fond orange du thème, texte lisible");
                Assert.That(rules, Does.Not.Contain(".sheet-tab.active,.dash-reading"), "l'onglet des fiches n'a plus le simple soulignement");
            });
        }

        void Preview_WhenBase_ShouldUseItsColorsAndNoShapes()
        {
            var light = ThemeTokens.Preview(BuiltInThemes.Base, dark: false);
            var dark = ThemeTokens.Preview(BuiltInThemes.Base, dark: true);

            Assert.Multiple(() =>
            {
                Assert.That((light.Sidebar, light.Page, light.Card, light.Accent, light.Hero, light.Radius), Is.EqualTo(("#0E1A2B", "#F1F4F8", "#FFFFFF", "#BF551C", "#FFFFFF", 2)));
                Assert.That(dark.Accent, Is.EqualTo("#E8895A"));
                Assert.That(dark.Bubble, Is.Null);
            });
        }

        void SoberRules_WhenRead_ShouldKeepToThemeTokensAndNeverSetARadius()
        {
            var rules = ThemeSoberCss.Rules;

            Assert.Multiple(() =>
            {
                Assert.That(System.Text.RegularExpressions.Regex.Matches(rules, @"radius\s*:\s*(?!0[;}])"), Is.Empty, "seul --radius du thème règle l'arrondi (0 permis)");
                Assert.That(System.Text.RegularExpressions.Regex.Matches(rules, "#[0-9A-Fa-f]{3,8}\\b"), Is.Empty, "aucune couleur en dur : jetons du thème (le logo encode les siennes en %23)");
                Assert.That(rules.Count(c => c == '{'), Is.EqualTo(rules.Count(c => c == '}')));
            });
        }

        void MailPalette_WhenThemeAndClassicTemplate_ShouldRecolorTheBrandColors()
        {
            var palette = MailPalette.From(BuiltInThemes.Base);

            Assert.Multiple(() =>
            {
                Assert.That(palette with { Font = MailPalette.DefaultFont }, Is.EqualTo(new MailPalette("#0E1A2B", "#BF551C", "#F1F4F8", "#5F6775", "#A84B19", "#F9EEE8")));
                Assert.That(palette.Recolor("<div style=\"background:#0E1A2B;color:#BF551C\">"), Is.EqualTo("<div style=\"background:#0E1A2B;color:#BF551C\">"));
                Assert.That(MailPalette.From(new ThemeManifest { Name = "X" }), Is.EqualTo(MailPalette.Classic));
            });
        }

        void Build_WhenAValueIsNotAColor_ShouldLeaveItOut()
        {
            var manifest = new ThemeManifest { Name = "X", Light = new Dictionary<string, string> { ["primary"] = "red}body{x:y", ["bg-card"] = "#fff" } };

            var css = ThemeCss.Build(manifest, Url);

            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Not.Contain("red}"));
                Assert.That(css, Does.Contain("--bg-card:#fff;"));
            });
        }

        void SoberRules_WhenAHeadHoldsAnOpenMenu_ShouldRaiseThatHeadAboveTheCardsAndTheStickyTabsBelow()
        {
            var rules = ThemeSoberCss.Rules;

            Assert.Multiple(() =>
            {
                Assert.That(rules, Does.Contain(".help-top):has([role=\"menu\"]){z-index:30}"), "le bandeau est isolé (isolation) : sans z-index, la carte du dessous couvre le menu");
                Assert.That(rules, Does.Not.Contain("overflow:hidden"), "un bandeau qui coupe son menu");
            });
        }

        void Build_WhenRadiusGiven_ShouldKeepPillsRoundOnlyForStrongRadius(int radius, string pill)
        {
            var css = ThemeCss.Build(new ThemeManifest { Name = "X", Radius = radius }, Url);

            Assert.That(css, Does.Contain($":root:root{{--radius:{radius}px;--radius-pill:{pill}}}"));
        }

        void IsValidValue_WhenFontToken_ShouldAcceptOnlyFamilyNames(string value, bool expected) =>
            Assert.That(ThemeTokens.IsValidValue("font-sans", value), Is.EqualTo(expected));

        void Build_WhenNoRadius_ShouldLeaveTheInterfaceRadius() =>
            Assert.That(ThemeCss.Build(new ThemeManifest { Name = "X" }, Url), Does.Not.Contain("--radius"));

        void Slug_WhenNameGiven_ShouldKeepLettersDigitsAndHyphens(string name, string expected) =>
            Assert.That(ThemeTokens.Slug(name), Is.EqualTo(expected));

        void IsColor_WhenValueGiven_ShouldAcceptOnlyHexRgbAndTransparent(string value, bool expected) =>
            Assert.That(ThemeTokens.IsColor(value), Is.EqualTo(expected));

        void IsValidValue_WhenShadow_ShouldAcceptNoneOrSimpleShadows(string value, bool expected) =>
            Assert.That(ThemeTokens.IsValidValue("shadow-card", value), Is.EqualTo(expected));
    }
}
