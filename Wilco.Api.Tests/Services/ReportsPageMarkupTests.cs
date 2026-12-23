namespace Wilco.Api.Tests.Services;

/// <summary>Reports page, markup: guards read in the source.</summary>
[TestFixture]
public sealed class ReportsPageMarkupTests
{
    // "Only items to handle" was a checkbox inside a pill.
    [Test]
    public void OnlyToTreat_ShouldBeAToggleButtonAndNeverACheckbox()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("type=\"checkbox\""), "aucune case dans la barre d'un rapport");
            Assert.That(page, Does.Contain("""class="facet-toggle @(_OnlyToTreat ? "on" : "")" aria-pressed="@(_OnlyToTreat ? "true" : "false")" """),
                "bouton à bascule, état lu par aria-pressed");
            Assert.That(page, Does.Contain("""@T("Seulement à traiter")"""));
        });
    }

    // Reports only on its resources: an account limited to pools or VMs has neither infrastructure tile nor page
    // (capacity, updates, Ceph, network, availability); the load shows it its VMs.
    [Test]
    public void ReportsPage_WhenTheCallerReadsNoWholeDatacenter_ShouldHideTheInfrastructureReports()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("""_InfrastructureReports = new(StringComparer.Ordinal) { "pra", "updates", "ceph", "network", "availability" }"""));
            Assert.That(page, Does.Contain("@foreach (var info in VisibleReports)").And.Not.Contain("@foreach (var info in ToolCatalog.Reports)"), "tuiles de l'accueil");
            Assert.That(page, Does.Contain("(!ShowsInfrastructure && (_InfrastructureReports.Contains(Report)"), "page d'un rapport d'infrastructure : introuvable");
            Assert.That(page, Does.Contain("read.IsEmpty || read.CoversSomeDatacenter()"), "lecteur d'un datacenter entier : inchangé");
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).ReplaceLineEndings("\n");
}
