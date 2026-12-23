using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     PO feedback: Health has only one loading spinner; the maintenance wizard says what "Test" does,
///     offers "Test, then launch", keeps a VM on one line (aligned columns) and names each option pill.
/// </summary>
[TestFixture]
public sealed partial class RetoursMaintenanceMarkupTests
{
    private static string Web(params string[] parts) => Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. parts]);

    [Test]
    public void HealthPage_WhenLoading_ShouldShowOneSpinnerOnly()
    {
        var source = File.ReadAllText(Web("Pages", "Health", "HealthPage.razor"));
        var start = source.IndexOf("@if (report is null)", StringComparison.Ordinal);
        var end = source.IndexOf("else if (HealthPageRules.UnknownBlock", start, StringComparison.Ordinal);
        var loading = source[start..end];
        var all = Regex.Matches(loading, "<SectionLoad[^>]*>").Select(m => m.Value).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(all, Has.Count.EqualTo(4));
            Assert.That(all.Count(s => !s.Contains("Quiet=\"true\"", StringComparison.Ordinal)), Is.EqualTo(1), "une seule roue pour la page");
            Assert.That(source, Does.Contain("report is not null) { <LoadingSpinner Inline/> }"), "pas de roue dans l'en-tête avant la première lecture");
            Assert.That(File.ReadAllText(Web("Shared", "Components", "SectionLoad.razor")), Does.Contain("Quiet"));
        });
    }

    [Test]
    public void MaintenanceWizard_WhenTestButtons_ShouldBeExplicitWithIcons()
    {
        var source = RepositoryFiles.ReadSource(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Not.Contain("T(\"Valider\")"));
            Assert.That(Regex.Matches(source, Regex.Escape("@T(\"Tester sans rien changer\")")), Has.Count.EqualTo(2));
            Assert.That(Regex.Matches(source, Regex.Escape("@T(\"Tester puis lancer\")")), Has.Count.EqualTo(2));
            Assert.That(Regex.Matches(source, "bi-play-circle"), Has.Count.EqualTo(2));
            Assert.That(source, Does.Contain("SimulateThenStartAsync").And.Contain("SimulateThenStartClusterAsync"));
            Assert.That(source, Does.Contain("_Simulation is not { Passes: true }"));
            Assert.That(source, Does.Contain("PendingDecisions(_Preview) > 0"));
        });
    }

    [Test]
    public void MaintenanceWizard_WhenGuestRow_ShouldStayOnOneLine()
    {
        var css = File.ReadAllText(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.css"));
        var razor = File.ReadAllText(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Match(@"\.mw-vm \{ display: grid; grid-template-columns:[^}]*\}"));
            Assert.That(css, Does.Match(@"\.mw-vm-fate \{[^}]*flex-wrap: nowrap"));
            Assert.That(css, Does.Contain(".mw-vm-action"));
            Assert.That(razor, Does.Contain("class=\"mw-vm-action\"").And.Contain("class=\"mw-vm-extra\""));
        });
    }

    [Test]
    public void MaintenanceWizard_WhenOptionPills_ShouldNameWhatTheyDecide()
    {
        var source = File.ReadAllText(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("Migrations simultanées").And.Contain("Mise à jour par").And.Contain("Si une VM bloque"));
            Assert.That(source, Does.Contain("OptionsTip("));
            Assert.That(File.ReadAllText(Web("Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.css")), Does.Not.Contain(".mw-chip-label { display: none; }"));
            // Arrived through "Maintenance by zone" on a cluster without a two-server zone, the reason is given (never silent).
            var zone = source[source.IndexOf("@if (ByZoneOffered)", StringComparison.Ordinal)..source.IndexOf("@if (_MigrationPlan is { LocalDiskGuests.Count: > 0 } localPlan)", StringComparison.Ordinal)];
            Assert.That(zone, Does.Contain("else if (ByZone && _ClusterAction != ClusterMaintenanceAction.MoveOnly)").And.Contain("aucune zone Ceph n'a plusieurs serveurs"));
        });
    }

    [Test]
    public void MaintenanceSimulation_WhenShown_ShouldBeACardInThePageFlow()
    {
        var source = File.ReadAllText(Web("Shared", "Components", "Proxmox", "MaintenanceSimulation.razor"));
        Assert.That(source, Does.Contain("class=\"mw-card mw-sim\""));
    }
}
