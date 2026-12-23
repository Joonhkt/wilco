using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Administration and operations pages: the markup that keeps these defects from coming back.</summary>
[TestFixture]
public sealed class AdminPluralsMarkupTests
{
    private string _Front = "";

    [OneTimeSetUp]
    public void FindFront()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var front = Path.Combine(dir.FullName, "Wilco.Web");
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && File.Exists(Path.Combine(front, "App.razor")))
            {
                _Front = front;
                break;
            }
        }

        if (_Front.Length == 0)
            Assert.Fail("Wilco.Web/App.razor introuvable au-dessus du dossier des tests.");
    }

    private string Read(string file) => ReadSource(Path.Combine(_Front, file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SettingsPage_WhenSavingSeveralRestartSettings_ShouldAgreeThePlural", SettingsPage_WhenSavingSeveralRestartSettings_ShouldAgreeThePlural),
            ("DatacentersPage_WhenOneDatacenterArmed_ShouldSayItInTheSingular", DatacentersPage_WhenOneDatacenterArmed_ShouldSayItInTheSingular));

        void SettingsPage_WhenSavingSeveralRestartSettings_ShouldAgreeThePlural() =>
            Assert.Multiple(() =>
            {
                Assert.That(SettingsPageRules.SavedMessage(3, 2), Does.Contain("dont 2 effectifs au prochain redémarrage"), "pluriel accordé");
                Assert.That(SettingsPageRules.SavedMessage(3, 1), Does.Contain("dont 1 effectif au prochain redémarrage"), "singulier accordé");
            });

        void DatacentersPage_WhenOneDatacenterArmed_ShouldSayItInTheSingular() =>
            Assert.That(Read("Pages/Datacenters/DatacentersPage.razor"), Does.Contain("""ArmedDatacenters.Count == 1 ? T("Désarmer le datacenter armé")"""), "singulier quand un seul datacenter est armé");
    }

}
