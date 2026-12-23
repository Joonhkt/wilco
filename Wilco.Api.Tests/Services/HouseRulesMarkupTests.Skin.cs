using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Skin guards (the whole interface in the skin): what the active theme styles must no longer be hard-coded in the
///     sources. A theme (.zip) sets its tokens, its rounding, its fonts, its logo and its loading spinner; nothing else must
///     decide on these elements.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [GeneratedRegex(@"(?<![\w-])spin(?![\w-])")]
    private static partial Regex SpinningIcon();

    [Test]
    public void LoadingIndicators_WhenScanned_ShouldNeverSpinABootstrapIconOutsideLoadingSpinner()
    {
        // No Bootstrap icon spins ("spin" class): "running" state of a badge, a task, a job, Refresh button during the read.
        // Everything goes through LoadingSpinner, whose image can be the theme's one (theme.json "spinner").
        // Intended exception: the "running" state of a task or an operation = <RunningIcon/> (turning arrows), without the "spin" class
        // (see LoadingIndicatorTests).
        var found = WebFiles(".razor")
            .Where(f => !f.EndsWith("LoadingSpinner.razor", StringComparison.Ordinal))
            .Where(f => SpinningIcon().IsMatch(Razor(f)))
            .Select(WebRelative)
            .ToList();

        var css = WebFiles(".css").Where(f => !f.EndsWith("theme.css", StringComparison.Ordinal)).Where(f => CssRules(f).Any(r => SpinningIcon().IsMatch(r.Selector) || r.Body.Contains("animation: spin", StringComparison.Ordinal)))
            .Select(WebRelative).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(found, Is.Empty, "skin : une icône Bootstrap qui tourne (classe « spin ») : utiliser <LoadingSpinner Inline=\"true\" />\n" + string.Join("\n", found));
            Assert.That(css, Is.Empty, "skin : règle CSS « spin » : l'indicateur « en cours » est LoadingSpinner (.app-spinner)\n" + string.Join("\n", css));
        });
    }

    [GeneratedRegex("<pre\\b[^>]*\\bclass=\"([^\"]+)\"")]
    private static partial Regex PreWithClass();

    [Test]
    public void Fonts_WhenAPreBlockHoldsCommandsOrScripts_ShouldKeepTheMonospaceFontOfTheTheme()
    {
        // A theme can give digits another font (font-num); a <pre> block (root script, Ceph commands, JSON) stays monospaced (font-mono).
        var preClasses = WebFiles(".razor").SelectMany(f => PreWithClass().Matches(Razor(f)).SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .Where(c => c != "font-mono").ToHashSet(StringComparer.Ordinal);
        var found = WebFiles(".css").SelectMany(f => CssRules(f).Where(r => r.Body.Contains("--font-num", StringComparison.Ordinal)
                && preClasses.Any(c => r.Selector.Contains("." + c + " ", StringComparison.Ordinal) || r.Selector.EndsWith("." + c, StringComparison.Ordinal)
                    || r.Selector.Contains("." + c + ",", StringComparison.Ordinal))).Select(r => WebRelative(f) + " : " + r.Selector))
            .ToList();

        Assert.That(found, Is.Empty, "skin : un bloc <pre> en police des chiffres (font-num) : garder var(--font-mono)\n" + string.Join("\n", found));
    }

    [Test]
    public void ActivePills_WhenTheyHoldACount_ShouldColourItLikeThePillText()
    {
        // The number of a chosen pill follows the theme's text (pill-active-text): bright blue on very light blue fell to 3.2:1 (3.6:1 in dark
        // mode).
        var rules = WebFiles(".css").SelectMany(CssRules)
            .Where(r => (r.Selector.Contains(".inv-view-pill.active .inv-kind-count", StringComparison.Ordinal)
                || r.Selector.Contains(".vr-await-pill.active .vr-await-count", StringComparison.Ordinal)) && !r.Selector.Contains("[b-", StringComparison.Ordinal))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(rules, Has.Count.EqualTo(2));
            Assert.That(rules.Where(r => !r.Body.Contains("var(--pill-active-text, var(--primary))", StringComparison.Ordinal)).Select(r => r.Selector), Is.Empty);
        });
    }

    [GeneratedRegex(@"wilco\.css")]
    private static partial Regex OldBrandLook();

    [Test]
    public void Fonts_WhenScanned_ShouldComeFromTheActiveThemeAndNoSheetShouldLoadOldBrandCss()
    {
        // No font is hosted or preloaded: the theme names its own (font-sans), otherwise system fonts. No page loads "wilco.css": the common look is
        // skin.css, all in tokens.
        var sheets = WebFiles(".css").Select(f => (File: WebRelative(f), Text: CssComment().Replace(File.ReadAllText(f), "")))
            .Concat(Files("Wilco.Portail", ".css").Select(f => (File: "Wilco.Portail/" + Path.GetFileName(f), Text: CssComment().Replace(File.ReadAllText(f), ""))));
        var pages = WebFiles(".razor").Select(f => (File: WebRelative(f), Text: Razor(f)));
        var found = sheets.Concat(pages).Where(x => OldBrandLook().IsMatch(x.Text)).Select(x => x.File).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(found, Is.Empty, "skin : feuille wilco.css posée d'office : la police vient du thème (font-sans), l'habillage commun est skin.css\n" + string.Join("\n", found));
            Assert.That(File.Exists(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "wilco.css")), Is.False, "wilco.css n'existe plus");
            Assert.That(Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "App.razor")), Does.Not.Contain("/fonts/"), "aucune police hébergée ni préchargée");
        });
    }

    [Test]
    public void MailsAndSwagger_WhenRead_ShouldCarryTheThemeLogoAndTheBrandName()
    {
        // Mails: the header of the report mail has its logo box (that of the default theme) and its font comes from the theme.
        var mail = Source("Entities", "Services", "ReportMailRender.cs");
        var program = Source("Wilco.Api", "Program.cs");

        Assert.Multiple(() =>
        {
            Assert.That(mail, Does.Contain("{Logo(baseUrl)}"), "skin : l'en-tête du mail n'a plus sa case de logo du thème");
            Assert.That(mail, Does.Contain("MailPalette.Current.LogoPath"));
            Assert.That(program, Does.Not.Contain("\"wilco API"), "skin : le titre de Swagger est le nom de l'application (AppIdentity), pas un nom en dur");
        });
    }

    [Test]
    public void StatsCards_WhenTwoSeries_ShouldKeepTheNameReadableAndTheTooltipOnOneLine()
    {
        // No cut or overlapping text: the name of a stats card does not shrink below its content, the two values of a two-curve
        // card go under the title, and the hover tooltip is never narrower than its text.
        var board = Source("Wilco.Web", "Pages", "Stats", "StatsCardBody.razor.css");
        var chart = Source("Wilco.Web", "Pages", "Stats", "StatsChart.razor.css");

        Assert.Multiple(() =>
        {
            Assert.That(board, Does.Contain(".stats-card-head { display: flex; flex-wrap: wrap;"));
            Assert.That(board, Does.Contain("min-width: min-content"));
            Assert.That(board, Does.Contain(".stats-current.stats-current-multi"));
            Assert.That(chart, Does.Contain("width: max-content"));
        });
    }

    [Test]
    public void StatsBoard_WhenAMeasureIsOpen_ShouldOfferTheDedicatedPageNextToThePeriodsAndSyncTheHover()
    {
        // A button next to the periods leads to a dedicated page, and the hover on a chart is followed in all of them: the button opens in a
        // new tab (large format and panel), the dedicated page shows only one measure, and all charts read a single shared hover.
        var board = Source("Wilco.Web", "Pages", "Stats", "StatsBoard.razor");
        var slide = Source("Wilco.Web", "Pages", "Stats", "StatsSlide.razor");
        var chart = Source("Wilco.Web", "Pages", "Stats", "StatsChart.razor");
        var chartCss = Source("Wilco.Web", "Pages", "Stats", "StatsChart.razor.css");

        Assert.Multiple(() =>
        {
            var header = board[..board.IndexOf("</header>", StringComparison.Ordinal)];
            Assert.That(header.IndexOf("stats-seg", StringComparison.Ordinal), Is.LessThan(header.IndexOf("SoloButton(", StringComparison.Ordinal)), "le bouton suit les périodes");
            Assert.That(board, Does.Contain("bi-box-arrow-up-right").And.Contain("@T(\"Page dédiée\")").And.Contain("target=\"_blank\" rel=\"noopener\"")
                .And.Contain("@T(\"Ouvrir cette mesure seule dans un nouvel onglet\")").And.Contain("StatsRules.SoloQuery("), "bouton « Page dédiée » dans un nouvel onglet");
            Assert.That(board, Does.Contain("SoloCard is { } solo").And.Contain("@T(\"Toutes les stats\")"), "page dédiée : la carte seule et le retour au tableau");
            Assert.That(slide, Does.Contain("PageHref(_Timeframe, solo: true, metric: _Card?.Metric)").And.Contain("target=\"_blank\"").And.Contain("@T(\"Page dédiée\")"), "volet : même bouton");
            Assert.That(board, Does.Contain("<CascadingValue Value=\"_Hover\" IsFixed=\"true\">"), "un seul survol pour tous les graphiques");
            Assert.That(chart, Does.Contain("[CascadingParameter]").And.Contain("StatsRules.NearestIndex(").And.Contain("@onpointerenter=").And.Contain("@onpointerleave="), "chaque graphique lit et écrit le survol partagé");
            Assert.That(chartCss, Does.Contain(".stats-sync .sparkline-cursor").And.Contain("pointer-events: none"), "trait et bulle synchronisés sans prise sur la souris");
            Assert.That(Regex.Count(chart, "<span class=\"sparkline-tip"), Is.EqualTo(1), "vitesse : une seule bulle par graphique, remplie au survol");
        });
    }

    [Test]
    public void StatsTiles_WhenClicked_ShouldBeButtonsOpeningTheSlideThatClosesOnEscape()
    {
        // A click on a stat leads to its detail: the whole tile is a button (keyboard included),
        // the panel closes with Escape, the cross or the overlay; full pages carry it, the page in the side-by-side view does not.
        var entry = Source("Wilco.Web", "Shared", "Components", "Proxmox", "StatsEntry.razor");
        var panel = Source("Wilco.Web", "Shared", "Components", "Proxmox", "SidePanel.razor");
        var slide = Source("Wilco.Web", "Pages", "Stats", "StatsSlide.razor");
        var vm = Source("Wilco.Web", "Pages", "Vms", "VmDetail.razor");

        Assert.Multiple(() =>
        {
            Assert.That(entry, Does.Contain("role=\"button\" tabindex=\"0\"").And.Contain("@onkeydown=\"KeyAsync\"").And.Contain("e.Key is \"Enter\" or \" \""));
            // The ↗ arrow leads to the full page; it is a link placed NEXT TO the button, never inside it.
            var button = entry[entry.IndexOf("role=\"button\"", StringComparison.Ordinal)..entry.IndexOf("</div>", StringComparison.Ordinal)];
            Assert.That(button, Does.Not.Contain("<a "), "flèche ↗ : pas de lien dans le bouton");
            Assert.That(entry, Does.Contain("StatsRules.TileOpening(").And.Contain("<a class=\"stats-entry-arrow\" href=\"@full\""), "flèche ↗ : lien vers la page de stats complète");
            // Each arrow carries the name of its measure (8 identical "All stats" for a screen reader), 40 px click area.
            Assert.That(entry, Does.Contain("aria-label=\"@T(\"{0} : page complète\", Title)\""), "flèche ↗ : nom accessible propre à la mesure");
            Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Shared/Components/Proxmox/StatsEntry.razor.css")),
                Does.Contain("a.stats-entry-arrow::after { content: \"\"; position: absolute;").And.Contain("width: 40px; height: 40px;"), "flèche ↗ : zone de clic de 40 px");
            Assert.That(slide, Does.Contain("<SidePanel").And.Contain("Wide=\"true\""));
            Assert.That(panel, Does.Contain("e.Key == \"Escape\"").And.Contain("side-panel-backdrop\" @onclick=\"CloseAsync\""));
            Assert.That(vm, Does.Contain("@if (!Embedded)").And.Contain("<StatsSlide Host=\"Slide\"/>"));
            // The live curves dialog also leads to the stats page of its object.
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Charts", "LiveDetailHost.razor"), Does.Contain("AppLinks.ClusterStats(").And.Contain("@T(\"Toutes les stats\")"));
            foreach (var page in new[] { "NodeDetail.razor", "DatacenterDetail.razor" })
                Assert.That(Source("Wilco.Web", "Pages", "Datacenters", page), Does.Contain("<StatsSlide Host=\"_Slide\"/>"), page);
            foreach (var (folder, file) in new[] { ("Datacenters", "NodePlan.razor"), ("Datacenters", "NodePlanLoad.razor"), ("Datacenters", "DatacenterOverview.razor"), ("Vms", "GuestSummaryTab.razor") })
                Assert.That(Source("Wilco.Web", "Pages", folder, file), Does.Contain("<StatsEntry Request=").And.Not.Contain("<StatsEntry Href="), file);
        });
    }

    [Test]
    public void Fonts_WhenAMachineStringIsShown_ShouldStayMonospaceInEveryTheme()
    {
        // Fingerprints, tokens, secrets, addresses, paths and file names stay monospaced even with a font dedicated to digits.
        // .font-mono = font-mono token; .font-num (theme's digit font) is for a number; "font-monospace" exists in no style sheet.
        var machine = new[] { "fingerprint", "secret", "-addr", "-url", "-kid", "-target", "nd-mono", "iso-mono", "pa-url", "cd-chip", "correlation-chip" };
        var wrong = WebFiles(".css").SelectMany(f => CssRules(f).Where(r => r.Body.Contains("--font-num", StringComparison.Ordinal)
                && (r.Selector == ".font-mono" || machine.Any(k => r.Selector.Contains(k, StringComparison.Ordinal)))).Select(r => WebRelative(f) + " : " + r.Selector))
            .ToList();
        var undefinedClass = WebFiles(".razor").Where(f => Razor(f).Contains("font-monospace", StringComparison.Ordinal)).Select(WebRelative).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(wrong, Is.Empty, "skin : chaîne de machine en police des chiffres : var(--font-mono)\n" + string.Join("\n", wrong));
            Assert.That(undefinedClass, Is.Empty, "skin : « font-monospace » n'est définie nulle part : utiliser font-mono\n" + string.Join("\n", undefinedClass));
        });
    }

    [Test]
    public void Fonts_WhenASheetWantsMonospace_ShouldUseTheThemeToken()
    {
        // Consolas or ui-monospace written in a style sheet give a font other than the token's (Cascadia Code) where they are missing.
        var literal = WebFiles(".css").Where(f => WebRelative(f) != "wwwroot/css/theme.css")
            .SelectMany(f => CssRules(f).Where(r => MonospaceFamily().IsMatch(r.Body) && !r.Body.Contains("var(--font-mono", StringComparison.Ordinal))
                .Select(r => WebRelative(f) + " : " + r.Selector.Trim()))
            .ToList();

        Assert.That(literal, Is.Empty, "skin : police à chasse fixe = var(--font-mono), jamais une famille écrite dans la feuille\n" + string.Join("\n", literal));
    }

    [GeneratedRegex(@"font-family\s*:[^;]*\b(?:monospace|Consolas|Cascadia|ui-monospace|Courier)")]
    private static partial Regex MonospaceFamily();

    [Test]
    public void PrimaryButtons_WhenWhiteOnTheMainBlue_ShouldReachFourPointFiveToOne()
    {
        // Button text (13 px, weight 500) is not "large text": #BF551C (3.7:1) does not pass, the solid background is a darker blue.
        var theme = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "theme.css"));
        var fills = Regex.Matches(theme, @"--primary-fill(-hover)?:\s*(#[0-9A-Fa-f]{6})").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        var low = fills.Where(x => Contrast(x.Item2, "#FFFFFF") < 4.5).Select(x => x.Item2 + " " + Contrast(x.Item2, "#FFFFFF").ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(fills, Has.Count.GreaterThanOrEqualTo(6));
            Assert.That(low, Is.Empty, "skin : fond de bouton principal sous 4,5:1 avec le texte blanc\n" + string.Join("\n", low));
        });
    }

    [Test]
    public void PaleBlueBadges_WhenTheyCarryText_ShouldUseTheThemeTextColourNotTheBrightBlue()
    {
        // A pill or badge on a very light blue background written in bright blue (3.2:1) takes the theme's text (pill-active-text, fallback:
        // primary).
        var iconLike = new[] { "icon", "ico", "avatar", "dot", "arrow", "::selection", "-n", "svr-port" };
        var found = WebFiles(".css").SelectMany(f => CssRules(f).Where(r => Regex.IsMatch(r.Body, @"background(-color)?:\s*var\(--(primary-light|selected-bg)\)")
                && Regex.IsMatch(r.Body, @"(?<![-\w])color:\s*var\(--primary\)") && !iconLike.Any(k => r.Selector.Contains(k, StringComparison.Ordinal)))
            .Select(r => WebRelative(f) + " : " + r.Selector)).ToList();

        Assert.That(found, Is.Empty, "skin : texte en bleu vif sur bleu clair : color: var(--pill-active-text, var(--primary))\n" + string.Join("\n", found));
    }

    [GeneratedRegex(@"hover|focus|(^|[\s>])i(:\w+)?\s*$|\si\b|icon|ico\b|\.bi\b|dot|arrow|::before|::after|svg|border|spin|running|title-accent|moon|select-tick|reconnect|chev|-busy|wall-brand")]
    private static partial Regex NotATextRule();

    [Test]
    public void BlueText_WhenWrittenOnACardOrThePage_ShouldUseTheThemeTextColourNotTheBrightBlue()
    {
        // Text (link, label, counter) in bright blue #BF551C on white falls to 3.7:1: color: var(--pill-active-text, var(--primary));
        // icons, dots, borders and hovers keep the bright blue (3:1 is enough for a graphic).
        var found = WebFiles(".css").Where(f => !f.EndsWith("theme.css", StringComparison.Ordinal)).SelectMany(f => CssRules(f)
                .Where(r => Regex.IsMatch(r.Body, @"(?<![-\w])color:\s*var\(--primary\)\s*;") && !Regex.IsMatch(r.Body, @"background|border|fill:|stroke")
                    && !r.Selector.Split(',').All(x => NotATextRule().IsMatch(x.Trim())))
            .Select(r => WebRelative(f) + " : " + r.Selector)).ToList();

        Assert.That(found, Is.Empty, "skin : texte en bleu vif sur fond clair : color: var(--pill-active-text, var(--primary))\n" + string.Join("\n", found));
    }

    [Test]
    public void StatusColours_WhenWrittenAsTextOrUnderText_ShouldReachFourPointFiveToOneInEveryTheme()
    {
        // "TEST" (3.3:1), "Info" (4.1:1), "high" in dark mode (3.35:1), the live "3 s" (4.2:1) and white text on amber (3.2:1)
        // go through text tokens: *-text on the card background, risk-high-fg, on-warning, primary-dark in the wilco dark theme.
        var theme = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "theme.css"));
        static List<string> Values(string css, string token) => Regex.Matches(css, @"--" + Regex.Escape(token) + @":\s*(#[0-9A-Fa-f]{6})").Select(m => m.Groups[1].Value).ToList();
        var pairs = new List<(string Name, string Fg, string Bg)>
        {
            ("success-text/success-bg clair", Values(theme, "success-text")[0], Values(theme, "success-bg")[0]),
            ("danger-text/danger-bg clair", Values(theme, "danger-text")[0], Values(theme, "danger-bg")[0]),
            ("info-text/blanc clair", Values(theme, "info-text")[0], "#FFFFFF"),
            ("warning-text/warning-bg clair", Values(theme, "warning-text")[0], Values(theme, "warning-bg")[0]),
            ("on-warning/warning clair", Values(theme, "on-warning")[0], Values(theme, "warning")[0]),
            ("on-warning/warning sombre", Values(theme, "on-warning")[1], Values(theme, "warning")[1]),
            ("risk-high-text/risk-high-bg clair", Values(theme, "risk-high-text")[0], Values(theme, "risk-high-bg")[0]),
            ("risk-high-text/risk-high-bg sombre", Values(theme, "risk-high-text")[1], Values(theme, "risk-high-bg")[1]),
            ("risk-high-fg clair", Values(theme, "risk-high-fg")[0], "#FFFFFF"),
            ("risk-high-fg sombre", Values(theme, "risk-high-fg")[1], "#1A2032"),
            ("primary-dark/primary-light wilco clair", Values(theme, "primary-dark")[0], Values(theme, "primary-light")[0]),
            ("primary-dark/primary-light wilco sombre", Values(theme, "primary-dark")[1], Values(theme, "primary-light")[1]),
        };
        var low = pairs.Where(x => Contrast(x.Fg, x.Bg) < 4.5).Select(x => x.Name + " " + Contrast(x.Fg, x.Bg).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).ToList();

        Assert.That(low, Is.Empty, "skin : texte sous 4,5:1\n" + string.Join("\n", low));
    }

    [Test]
    public void StatusBadges_WhenTheyCarryText_ShouldUseTheTextTokenAndNoOpacity()
    {
        // The text of a state badge (TEST, PRODUCTION) takes the *-text token, never the bright color (3.3:1); thin text on a colored background does
        // not lose its contrast through an opacity (the live "3 s" pill, the address under "Proxmox VE" of Web links); the sliding segment pill has
        // the theme's solid background.
        var css = WebFiles(".css").SelectMany(f => CssRules(f).Select(r => (File: WebRelative(f), r.Selector, r.Body))).ToList();
        var badges = css.Where(r => Regex.IsMatch(r.Selector, @"^\.protection-badge\.protection-(test|production)$") && !Regex.IsMatch(r.Body, @"(?<![-\w])color:\s*var\(--(success|danger)-text\)"))
            .Select(r => r.File + " : " + r.Selector).ToList();
        var faded = css.Where(r => Regex.IsMatch(r.Selector, @"^\.live-badge small$|^\.links-main > \.text-muted$") && r.Body.Contains("opacity", StringComparison.Ordinal))
            .Select(r => r.File + " : " + r.Selector).ToList();
        var slider = css.Where(r => r.Selector.Trim() == ".slide-seg::before" && r.Body.Contains("content:", StringComparison.Ordinal) && !r.Body.Contains("background: var(--primary-fill, var(--primary))", StringComparison.Ordinal))
            .Select(r => r.File + " : " + r.Selector).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(badges, Is.Empty, "skin : badge TEST/PRODUCTION : color: var(--success-text) ou var(--danger-text)\n" + string.Join("\n", badges));
            Assert.That(faded, Is.Empty, "skin : texte fin sur fond coloré sans opacité\n" + string.Join("\n", faded));
            Assert.That(slider, Is.Empty, "skin : pastille glissante des segments : background: var(--primary-fill, var(--primary))\n" + string.Join("\n", slider));
        });
    }

    private static double Contrast(string a, string b)
    {
        static double Luminance(string hex)
        {
            static double Channel(int v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(Convert.ToInt32(hex[1..3], 16)) + 0.7152 * Channel(Convert.ToInt32(hex[3..5], 16)) + 0.0722 * Channel(Convert.ToInt32(hex[5..7], 16));
        }

        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
