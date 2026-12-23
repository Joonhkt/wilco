namespace Wilco.Api.Tests.Services;

/// <summary>
///     PO rules at 390 px: nothing cut off, nothing red before the first click.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    [Test]
    public void TaskKpis_WhenPhoneWidth_ShouldFitOneRowWithoutScroll()
    {
        var css = Source("Wilco.Web", "Pages", "Tasks", "TaskList.razor.css");
        var phone = css[css.IndexOf("@media (max-width: 479px)", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(phone, Does.Contain("flex: 1 1 0;").And.Contain("flex-direction: column;"), "Les cinq chiffres clés se partagent la largeur, pastille au-dessus du nombre");
            Assert.That(phone, Does.Contain("clip-path: inset(50%);"), "Le libellé reste lisible pour les lecteurs d'écran, sans rangée coupée");
        });
    }

    [Test]
    public void ActionRows_WhenPhoneWidth_ShouldNotGrowFromAFlexBasisThatRowFitMeasures()
    {
        var css = Source("Wilco.Web", "wwwroot", "css", "proxmox.css");

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain(".na[data-row-fit] > .na-btn { flex: 0 0 auto; }"), "Un bouton d'une rangée row-fit garde sa largeur de contenu sous 640 px");
            Assert.That(css, Does.Contain(".na[data-row-fit] > .na-mass { flex: 0 0 auto; margin-left: 0; }"), "« Actions de masse » ne prend pas 100 % de la rangée mesurée");
        });
    }

    [Test]
    public void NewContainerDialog_WhenOpened_ShouldSayTheRootAccessReasonOnlyAfterAClickOrABlur()
    {
        var markup = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "NewVmDialog.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("@if (AccessReasonShown && LxcAccessRefusal is { } accessRefusal)"), "La raison de l'accès root attend le premier clic ou la sortie du champ");
            Assert.That(markup, Does.Contain("@onblur=\"() => _AccessAsked = true\""), "Sortir du mot de passe suffit à la dire");
            Assert.That(markup, Does.Contain("Blocker is { } blocker && (!AccessPending || _AccessAsked))"), "Le pied ne la dit pas non plus à l'ouverture");
            Assert.That(markup, Does.Contain("disabled=\"@((!CanCreate && !AccessPending) || !_Ready)\""), "« Créer » reste cliquable quand seul l'accès root manque, pour le dire au clic");
        });
    }

    [Test]
    public void RamReclaimNodes_WhenPhoneWidth_ShouldStackInsideTheCard()
    {
        var css = Source("Wilco.Web", "Pages", "Tools", "RamReclaimPanel.razor.css");
        var phone = css[css.IndexOf("@media (max-width: 640px)", StringComparison.Ordinal)..];
        var markup = Razor(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "RamReclaimPanel.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(phone, Does.Contain(".ramr-node-head { display: none; }").And.Contain("grid-template-columns: 1fr 1fr;").And.Contain(".ramr-vms { display: block;"), "au téléphone le tableau des nœuds s'empile dans la carte, celui des VM défile dans son cadre");
            Assert.That(markup, Does.Contain("data-label=\"@T(\"Utilisée par Proxmox\")\""), "chaque valeur porte son libellé quand l'en-tête est masqué");
        });
    }

    [Test]
    public void ActionPlannerHint_WhenVmChains_ShouldNotPromiseOneVmAfterTheOther()
    {
        var form = Source("Wilco.Web", "Pages", "Tools", "ActionPlannerFormPage.razor.cs");
        var runner = Source("Wilco.Api", "Services", "ActionPlanRunner.cs");

        Assert.Multiple(() =>
        {
            Assert.That(form, Does.Not.Contain("une VM après l'autre, arrêt à la première erreur"), "les VM avancent à plusieurs, un échec n'arrête que sa VM");
            Assert.That(form, Does.Contain("ActionScheduleRules.RunsVmChains"), "le sous-titre lit la même règle que le passage");
            Assert.That(runner, Does.Contain("ActionScheduleRules.RunsVmChains"), "le passage lit la même règle que le sous-titre");
        });
    }

    [Test]
    public void InventoryNames_WhenTheNameColumnIsNarrow_ShouldWrapAtEveryDesktopWidth()
    {
        // Text never cut: at 1280 and 1500 px the name column tightens when a column appears: "…" came back.
        var css = Source("Wilco.Web", "Pages", "Vms", "VmInventory.razor.css").ReplaceLineEndings("\n");
        var desktop = css.IndexOf("@media (min-width: 640px) {\n    .inv-name-cell { white-space: normal; }", StringComparison.Ordinal);

        Assert.That(desktop, Is.GreaterThan(0), "le nom passe à la ligne à toute largeur d'ordinateur, plus de borne à 1279 px");
        Assert.That(css[desktop..], Does.Contain(".inv-name { overflow: visible; text-overflow: clip; white-space: normal;"));
    }

    [Test]
    public void RowFitBars_WhenThePhoneIsNarrowerThanTheirKeptEntries_ShouldWrapNotWidenThePage()
    {
        // --rf-min widened the header beyond the screen (13 pages); a common rule, after folding, wraps onto the next line.
        var css = CssComment().Replace(Source("Wilco.Web", "wwwroot", "css", "proxmox.css"), "");
        var start = css.IndexOf("[data-row-fit=\"actions\"], [data-row-fit=\"filters\"] { flex-wrap: wrap !important; min-width: 0 !important;", StringComparison.Ordinal);
        var media = start < 0 ? -1 : css.LastIndexOf("@media (max-width: 575px) {", start, StringComparison.Ordinal);
        var block = media < 0 ? "" : css[media..css.IndexOf("\n}", start, StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("max-width: 100%").And.Contain("[data-row-fit] > .search-wrapper { flex-basis: 9rem; }"), "téléphone : une entrée gardée ne dépasse pas l'écran");
            Assert.That(block, Does.Not.Contain("kpi"), "Une rangée de chiffres reste une rangée qui défile");
        });
    }

    [Test]
    public void TableScrollers_WhenTheyScrollSideways_ShouldBePositionedSoHiddenLabelsStayInside()
    {
        // A .visually-hidden label (absolute position) of a wide table went out of the non-positioned frame and widened the page.
        var loose = WebFiles(".css").SelectMany(f => CssRules(f).Where(r => r.Selector.Trim().EndsWith("-table-wrap", StringComparison.Ordinal)
                && r.Body.Contains("overflow-x: auto", StringComparison.Ordinal) && !r.Body.Contains("position: relative", StringComparison.Ordinal))
            .Select(r => WebRelative(f) + " : " + r.Selector.Trim())).ToList();

        Assert.That(loose, Is.Empty, "un cadre qui défile de côté est positionné (comme .table-responsive)\n" + string.Join("\n", loose));
    }

    [Test]
    public void CreatedTokenHint_WhenChipsShownInline_ShouldKeepThemOnTheTextLine()
    {
        var css = Source("Wilco.Web", "Pages", "Account", "ApiTokensBlock.razor.css");

        Assert.That(css, Does.Contain(".tokens-created-hint ::deep .tkr-chips, .tokens-created-hint ::deep .tkp-chips { display: inline-flex; flex-basis: auto; vertical-align: middle; }"),
            "« Droits : […] · expire le … » et « Où : […] » tiennent chacun sur une ligne");
    }

    [Test]
    public void LocalCookieCheck_WhenTheSessionIsClosedInMemory_ShouldSignOutBeforeTheRereadInterval()
    {
        var code = Source("Wilco.Web", "Services", "Auth", "LocalAuthentication.cs");
        var closed = code.IndexOf(".IsClosed(principal)", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(closed, Is.GreaterThan(0), "session close (mot de passe changé ailleurs) relevée à chaque requête");
            Assert.That(closed, Is.LessThan(code.IndexOf("now - refreshed < interval", StringComparison.Ordinal)), "avant le retour de l'intervalle de relecture");
            Assert.That(code[closed..(closed + 200)], Does.Contain("RefreshPath"), "la relecture après changement garde la session qui l'a fait");
        });
    }
}
