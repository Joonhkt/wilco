namespace Wilco.Api.Tests.Services;

/// <summary>
///     Operations area: bell (row of badges never squashed), Audit at 1400 px (no sideways scrolling and no
///     cut column), Health (the spinner does not touch the text of the verification banner).
/// </summary>
[TestFixture]
public sealed class BellAuditHealthMarkupTests
{
    [Test]
    public void Markup_WhenScenarios_ShouldKeepTheOperationsZoneFixes() => Scenarios.Run(
        ("Cloche : la rangée de pastilles ne rétrécit pas dans le panneau en colonne (10 px de haut avec 70 lignes)", () =>
        {
            var css = Read("Wilco.Web", "Shared", "Components", "Layout", "NotificationBell.razor.css");
            Assert.That(css, Does.Contain(".bell-pills { flex: none; flex-wrap: nowrap;"));
        }),
        ("Audit : à 1400 px (cadre de 1105 px) origine et type partent avant Datacenter et Durée, la corrélation avant eux, colonnes étroites", () =>
        {
            var css = Read("Wilco.Web", "Pages", "Audit", "AuditList.razor.css");
            Assert.That(css, Does.Contain("@container (max-width: 1300px) {\n    .audit-table .col-corr { display: none; }"));
            Assert.That(css, Does.Contain("@container (max-width: 1200px) {\n    .audit-table .col-icon.col-opt { display: none; }"));
            Assert.That(css, Does.Contain(".audit-table .col-user {\n    min-width: 6.5rem;").And.Contain(".audit-table .col-entity {\n    min-width: 9rem;"));
        }),
        ("Santé : la roue et le texte du bandeau de vérification sont séparés par un espace", () =>
        {
            var markup = Read("Wilco.Web", "Pages", "Health", "HealthPage.razor");
            var css = Read("Wilco.Web", "Pages", "Health", "HealthPage.razor.css");
            Assert.That(markup, Does.Contain("<span class=\"health-progress-text\">").And.Contain("<span>@progress</span>"));
            Assert.That(css, Does.Match(@"\.health-progress-text \{\s*display: flex;\s*align-items: center;\s*gap: 0\.5rem;"));
        }));

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).ReplaceLineEndings("\n");
}
