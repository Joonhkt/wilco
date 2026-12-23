namespace Wilco.Api.Tests.Services;

/// <summary>Defects of the VM and storage tiles fixed in the pages: what is checked in their sources.</summary>
[TestFixture]
public sealed class GuestAndStorageTilesMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GuestSummaryTab_WhenTilesAreNarrow_ShouldKeepShortTitlesAndNeverCutAWord", GuestSummaryTab_WhenTilesAreNarrow_ShouldKeepShortTitlesAndNeverCutAWord),
            ("StorageIoTiles_WhenIostatIsMissing_ShouldSayThatTheScriptUpdateInstallsIt", StorageIoTiles_WhenIostatIsMissing_ShouldSayThatTheScriptUpdateInstallsIt),
            ("StorageIoTiles_WhenIostatIsMissing_ShouldSayItOnTheTileNotOnlyOnHover", StorageIoTiles_WhenIostatIsMissing_ShouldSayItOnTheTileNotOnlyOnHover));

        void GuestSummaryTab_WhenTilesAreNarrow_ShouldKeepShortTitlesAndNeverCutAWord()
        {
            var markup = Read("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            var startup = markup[markup.IndexOf("vm-access-tight", StringComparison.Ordinal)..];
            startup = startup[..startup.IndexOf("</strong>", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(startup, Does.Contain("@T(\"Démarrage\")").And.Not.Contain("Démarrage auto"), "« Démarra / ge auto » : un seul mot, la tuile dit le reste au survol");
                Assert.That(markup, Does.Contain("T(\"pas de relance\")").And.Not.Contain("pas de relance automatique"), "« pas de relance autom… » tronqué");
            });
        }

        void StorageIoTiles_WhenIostatIsMissing_ShouldSayThatTheScriptUpdateInstallsIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "NodePlan.razor"), Does.Contain("iostat absent du nœud : la mise à jour du script de maintenance installe sysstat"), "l'infobulle de la tuile du nœud");
                Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor"), Does.Contain("la mise à jour du script de maintenance installe sysstat"), "la tuile du datacenter");
                Assert.That(Read("Wilco.Web", "Shared", "Components", "Charts", "LiveDetailHost.razor"), Does.Contain("la mise à jour du script de maintenance installe sysstat"));
                Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor"), Does.Contain("n'a pas pu installer sysstat"), "version 31 : un échec d'installation est dit en clair");
            });
        }

        void StorageIoTiles_WhenIostatIsMissing_ShouldSayItOnTheTileNotOnlyOnHover()
        {
            // Lab: sysstat missing from all 3 nodes, the "Disks · IOPS" tile only had "—" and a tooltip.
            Assert.Multiple(() =>
            {
                Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "NodePlan.razor"), Does.Contain("T(\"iostat absent du nœud : mettre à jour le script\")").And.Contain("T(\"sysstat pas installé : {0}\", ioFailed)"));
                Assert.That(Read("Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor"),
                    Does.Contain("T(\"iostat absent de {0} : mettre à jour le script\", ObjectList.Values(noIostat))").And.Contain("T(\"sysstat pas installé : {0}\", ObjectList.Values(ioFailed))"));
            });
        }
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
