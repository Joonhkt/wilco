using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Snapshot before a package update": Yes by default, the retained choice otherwise; retained at launch only if it changes.</summary>
[TestFixture]
public sealed class SnapshotBeforeUpdatePreferenceTests
{
    private static string Read(params string[] path) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), .. path]));

    [TestCase(null, true)]
    [TestCase(true, true)]
    [TestCase(false, false)]
    public void Effective_WhenChoiceMissingOrGiven_ShouldBeYesUnlessTheyChoseNo(bool? chosen, bool expected) =>
        Assert.That(SnapshotBeforeUpdatePreference.Effective(chosen), Is.EqualTo(expected));

    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    [TestCase(false, false, false)]
    public void ShouldRemember_WhenTheBoxDiffersFromTheKeptChoice_ShouldBeTrueOnlyThen(bool kept, bool launched, bool expected) =>
        Assert.That(SnapshotBeforeUpdatePreference.ShouldRemember(kept, launched), Is.EqualTo(expected));

    [Test]
    public void PackagesDialog_WhenOpened_ShouldStartFromTheKeptChoiceAndRememberWhatIsLaunched()
    {
        var dialog = Read("Wilco.Web", "Shared", "Components", "Proxmox", "GuestPackagesDialog.razor");
        var account = Read("Wilco.Web", "Pages", "Account", "AccountPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("_Api.GetMySnapshotBeforeUpdateAsync()"), "la case s'ouvre sur Mon compte › Préférences");
            Assert.That(dialog, Does.Contain("SnapshotBeforeUpdatePreference.Effective("));
            Assert.That(dialog, Does.Contain("_Api.SetMySnapshotBeforeUpdateAsync(_Snapshot)"), "le choix lancé est retenu");
            Assert.That(dialog, Does.Contain("T(\"Retenu pour la prochaine fois\")"));
            Assert.That(dialog, Does.Contain("ShowAsync(targets, null, snapshot: false)"), "la reprise du suivi n'a pas de snapshot et ne touche pas au choix");
            Assert.That(account, Does.Contain("T(\"Snapshot avant une mise à jour des paquets\")"), "Mon compte › Préférences");
            Assert.That(account, Does.Contain("SetMySnapshotBeforeUpdateAsync(enabled)"));
        });
    }
}
