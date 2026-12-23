using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboEnvironmentGesturesTests
{
    [Test]
    public void SnapshotNameTaken_WhenTheNameExists_ShouldRefuseBeforeLaunching()
    {
        Assert.That(LaboValidator.SnapshotNameTaken("snap", ["a", "snap"]), Is.Not.Null);
        Assert.That(LaboValidator.SnapshotNameTaken("snap2", ["a", "snap"]), Is.Null);
    }

    private static string Razor(string name) => File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", "Labo", name));

    [TestCase("AccueilLabo.razor")]
    [TestCase("LaboAll.razor")]
    public void PowerAndDelete_WhenLaunchedFromAList_ShouldConfirmLikeTheEnvironmentPage(string page)
    {
        var source = Razor(page);
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("LaboPowerAction.Shutdown =>"), "Éteindre confirmé");
            Assert.That(source, Does.Contain("LaboPowerAction.Reboot =>"), "Redémarrer confirmé");
            Assert.That(source, Does.Contain("HeavyTargetName: env.Name"), "Supprimer demande le nom");
            Assert.That(source, Does.Contain("Sa VM et ses disques"), "singulier d'une seule VM");
        });
    }

    [Test]
    public void NewEnvironment_WhenTheMenuNavigatesToLabNewFromLab_ShouldOpenTheWindowOnTheAddressChange()
    {
        var source = Razor("AccueilLabo.razor");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("_Navigation.LocationChanged += OnLocationChanged"), "même composant pour /lab et /lab/new : l'adresse est suivie");
            Assert.That(source, Does.Contain("_Navigation.LocationChanged -= OnLocationChanged"), "abonnement retiré à la fermeture de la page");
        });
    }
}
