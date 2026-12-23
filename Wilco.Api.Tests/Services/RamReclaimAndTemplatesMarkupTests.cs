namespace Wilco.Api.Tests.Services;

/// <summary>
///     Free the RAM (a VM not done is never said to be "reclaimed", node measurement awaited), Windows
///     ISO offered, node RAM tile without overlap.
/// </summary>
[TestFixture]
public sealed class RamReclaimAndTemplatesMarkupTests
{
    [Test]
    public void Markup_WhenScenarios_ShouldMatchTheLaboValidation() => Scenarios.Run(
        ("Libérer la RAM : VM en échec « non faite : raison », gain affiché seulement s'il est positif, « mesure en cours » relue", () =>
        {
            var markup = Read("Wilco.Web", "Pages", "Tools", "RamReclaimPanel.razor");
            Assert.That(markup, Does.Contain("T(\"non faite : {0}\", vm.Reason").And.Contain("T(\"non faite : {0}\", v.Reason"));
            Assert.That(markup, Does.Not.Contain("T(\"échec : {0}\""), "plus d'« échec » à côté d'un montant");
            Assert.That(markup, Does.Contain("@if (n.RecoveredBytes > 0)"), "jamais « −0 o récupérés » en vert");
            Assert.That(markup, Does.Contain("n.Measuring ? T(\"mesure en cours\")").And.Contain("MeasureAgainAsync"), "le suivi est relu après la fin du job");
        }),
        ("Modèles › Windows : champs alignés en haut, deux colonnes pour que la clé produit tienne (règle : jamais de texte coupé)", () =>
        {
            var markup = Read("Wilco.Web", "Pages", "Isos", "ReadyTemplateDialog.razor");
            var css = Read("Wilco.Web", "Pages", "Isos", "ReadyTemplateDialog.razor.css");
            Assert.That(markup, Does.Contain("<div class=\"rtd-grid rtd-grid-win\">\n                    <div class=\"rtd-field\"><span>@T(\"Édition\")</span>"));
            Assert.That(css, Does.Contain(".rtd-grid label { display: grid; align-content: start;").And.Contain(".rtd-grid-win { grid-template-columns: repeat(2, minmax(0, 1fr)); }"));
        }),
        ("Nœud › tuile RAM : pastille « ≈ X · Libérer » sur la ligne du titre, cercle descendu et réduit, jamais dessous (règle : jamais de texte coupé)", () =>
        {
            var tile = Read("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var css = Read("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var node = Read("Wilco.Web", "Pages", "Datacenters", "NodePlan.razor");
            Assert.That(tile, Does.Contain("@(Corner is not null ? \"has-corner\" : null)"));
            Assert.That(css, Does.Contain(".ut.has-corner:not(.ut-s4):not(.is-detailed) .ut-ring { width: 104px; height: 104px; margin-top: 20px; }"));
            Assert.That(node, Does.Contain("<span class=\"text-muted\">≈ @DisplayFormat.Bytes(ram.RecoverableBytes)</span>"), "texte court : tient sur la ligne du titre");
        }));

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).ReplaceLineEndings("\n");
}
