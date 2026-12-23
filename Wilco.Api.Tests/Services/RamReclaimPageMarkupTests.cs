namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Free the RAM" as a dedicated page: a single
///     content (RamReclaimPanel) for the dialog and the page, the "Open as a page" arrow in the dialog header, launch within the page itself.
/// </summary>
[TestFixture]
public sealed class RamReclaimPageMarkupTests
{
    [Test]
    public void RamReclaim_WhenTheAnalysisCannotBeRead_ShouldOfferToReadItAgain() =>
        Assert.That(Read("RamReclaimPanel.razor"), Does.Contain("<ApiErrorAlert Error=\"_Error\" OnRetry=\"@(_Analysis is null ? EventCallback.Factory.Create(this, () => AnalyseAsync(false)) : default)\"/>"),
            "erreur de lecture : « Réessayer » relance l'analyse ; une erreur de lancement n'en offre pas");

    [Test]
    public void RamReclaim_WhenOpenedAsDialogOrPage_ShouldShareOnePanelWithoutCopy() => Scenarios.Run(
        ("la fenêtre et la page n'ont plus que la mise en page : le contenu, l'état et le lancement sont dans le panneau", () =>
        {
            var panel = Read("RamReclaimPanel.razor");
            var dialog = Read("RamReclaimDialog.razor");
            var page = Read("RamReclaimPage.razor");
            Assert.That(panel, Does.Contain("RenderFragment Analysis").And.Contain("RenderFragment Progress").And.Contain("RunClientInFormAsync").And.Contain("<OperationTargetCard"));
            Assert.That(dialog, Does.Contain("<RamReclaimPanel @ref=\"_Panel\"").And.Contain("@context.Body").And.Contain("@context.Footer"));
            Assert.That(page, Does.Contain("<RamReclaimPanel @ref=\"_Panel\"").And.Contain("@context.Body").And.Contain("@context.Footer"));
            foreach (var host in new[] { dialog, page })
                Assert.That(host, Does.Not.Contain("RenderFragment Analysis").And.Not.Contain("ApplyRamReclaimAsync").And.Not.Contain("<OperationTargetCard"), "pas de copie du contenu");
        }),
        ("fenêtre : flèche « Ouvrir en page » à droite du titre (bi-arrow-up-right), même onglet, seulement avant le lancement", () =>
        {
            var dialog = Read("RamReclaimDialog.razor");
            Assert.That(dialog, Does.Contain("TitleExtra=\"@(context.Analysing ? OpenPageLink(context) : null)\"").And.Contain("bi-arrow-up-right")
                .And.Contain("title=\"@T(\"Ouvrir en page\")\"").And.Contain("href=\"@panel.PageHref\""));
            Assert.That(dialog, Does.Not.Contain("target=\"_blank\""), "même onglet");
            Assert.That(Read("RamReclaimPanel.razor"), Does.Contain("AppLinks.RamReclaim(_DcId, _Nodes.Order(StringComparer.Ordinal)"), "datacenter, nœuds et seuil repris dans l'adresse");
        }),
        ("page : route /tools/ram-reclaim, retour au nœud, cible et armement dans la page, droit manquant dit comme dans la fenêtre", () =>
        {
            var page = Read("RamReclaimPage.razor");
            Assert.That(page, Does.Contain("@page \"/tools/ram-reclaim\"").And.Contain("AppLinks.Node(Dc, one.First())").And.Contain("T(\"Retour au nœud\")")
                .And.Contain("MissingFunctionText(Capabilities.Tools, dc)").And.Contain("ShowCrumb=\"false\""));
            Assert.That(page, Does.Contain("<footer class=\"ramr-page-foot\">@context.Footer</footer>"), "bouton Libérer sous le contenu");
        }));

    private static string Read(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", file)).ReplaceLineEndings("\n");
}
