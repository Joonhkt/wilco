using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Columns of the Tasks page: the table headers follow the column list (<see cref="TaskColumns" />), the table never
///     wraps, and the column choice is wired to the shared table.
/// </summary>
[TestFixture]
public sealed partial class TaskColumnsMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder ("Shared/Components/Proxmox/NodesTable.razor", "Nodes", "noeuds")""", () => OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder("Shared/Components/Proxmox/NodesTable.razor", "Nodes", "noeuds")),
            ("""OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder ("Pages/Datacenters/NodeGuestsTab.razor", "Guests", "vm-noeud")""", () => OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder("Pages/Datacenters/NodeGuestsTab.razor", "Guests", "vm-noeud")),
            ("""OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder ("Pages/Reports/AvailabilityReport.razor", "Availability", "disponibilite")""", () => OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder("Pages/Reports/AvailabilityReport.razor", "Availability", "disponibilite")),
            ("JobHistoryTab_ShouldDeclareItsColumnsInHeaderOrder", JobHistoryTab_ShouldDeclareItsColumnsInHeaderOrder),
            ("TaskTable_ShouldDeclareItsColumnsInHeaderOrder", TaskTable_ShouldDeclareItsColumnsInHeaderOrder));

        void OtherFitTables_ShouldDeclareTheirColumnsInHeaderOrder(string page, string columns, string id)
        {
            var markup = Read("Wilco.Web", Path.Combine(page.Split('/')));
            var expected = (columns switch { "Nodes" => TableColumns.Nodes, "Availability" => TableColumns.Availability, _ => TableColumns.Guests }).Select(c => c.Title);

            Assert.Multiple(() =>
            {
                Assert.That(HeaderTitles(markup), Is.EqualTo(expected), "un en-tête affiché par colonne, dans l'ordre (ExportOnly exclus)");
                Assert.That(markup, Does.Contain($"FitColumns=\"TableColumns.{columns}\"").And.Contain($"FitId=\"{id}\""));
                Assert.That(markup, Does.Not.Contain("\"min-width:1").And.Not.Contain("\"width:1%\""), "les largeurs viennent de TableColumns");
            });
        }

        void JobHistoryTab_ShouldDeclareItsColumnsInHeaderOrder()
        {
            var markup = Read("Wilco.Web", "Pages", "Tasks", "JobHistoryTab.razor");

            Assert.Multiple(() =>
            {
                Assert.That(HeaderTitles(markup), Is.EqualTo(TaskColumns.Jobs.Select(c => c.Title)), "un en-tête par colonne, dans l'ordre");
                Assert.That(markup, Does.Contain("FitColumns=\"TaskColumns.Jobs\"").And.Contain("FitId=\"jobs\""));
                Assert.That(markup, Does.Not.Contain("\"width:"), "les largeurs viennent de TaskColumns");
            });
        }

        void TaskTable_ShouldDeclareItsColumnsInHeaderOrder()
        {
            var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "TaskTable.razor");

            Assert.Multiple(() =>
            {
                Assert.That(HeaderTitles(markup), Is.EqualTo(TaskColumns.Proxmox(true).Select(c => c.Title)), "« Cible » seule est conditionnelle");
                Assert.That(markup, Does.Contain("FitColumns=\"_Columns\"").And.Contain("FitId=\"taches\"").And.Contain("TaskColumns.Proxmox(ShowTarget)"));
                Assert.That(markup, Does.Not.Contain("\"width:"), "les largeurs viennent de TaskColumns");
            });
        }
    }

    private static List<string> HeaderTitles(string markup) => [.. HeaderTitle().Matches(markup).Select(m => m.Groups["title"].Value)];

    [GeneratedRegex("""@sort\.Header\("(?<title>[^"]*)",""")]
    private static partial Regex HeaderTitle();

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
