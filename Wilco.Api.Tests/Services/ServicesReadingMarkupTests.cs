namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Reading" view of Reports › Services: fourth view next to By category, By VM and Links; table with selectable columns,
///     "Read again" of a VM through the page's API endpoint, link from the "execution blocked" line of the VM's Services tab.
/// </summary>
[TestFixture]
public sealed class ServicesReadingMarkupTests
{
    [Test]
    public void ServicesReport_ShouldOfferTheReadingViewAsAFourthViewWithAColumnsTable()
    {
        var markup = ServicesPage();

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("(View.Links, \"Liens\"), (View.Reading, \"Lecture\")"));
            Assert.That(markup, Does.Contain("FitColumns=\"TableColumns.Reading\""), "colonnes au choix, comme les autres tableaux");
            Assert.That(markup, Does.Contain("_Api.RefreshGuestServicesAsync(row.DatacenterId, row.VmId)"), "Relire : le point d'API de la fiche, une seule VM");
            Assert.That(markup, Does.Contain("_Api.DetectServicesAsync()"), "Lancer la détection : la vraie passe de lecture, pas l'affichage");
            Assert.That(markup, Does.Contain("T(\"Lancer la détection\")").And.Contain("T(\"Détecter\")").And.Contain("T(\"Rafraîchir l'affichage\")"));
            Assert.That(markup, Does.Contain("<RefreshButton").Or.Contain("bi bi-arrow-clockwise"), "petite icône sur les boutons (RefreshButton)");
        });
    }

    /// <summary>The Services page: markup, code (.razor.cs) and table of the Reading view, which lives in its component.</summary>
    private static string ServicesPage() => string.Concat(
        Read("Wilco.Web", "Pages", "Reports", "ServicesReport.razor"),
        Read("Wilco.Web", "Pages", "Reports", "ServicesReadingTable.razor"));

    private static string Read(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            dir = dir.Parent;
        return ReadSource(Path.Combine([dir!.FullName, .. path]));
    }
}
