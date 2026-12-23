namespace Wilco.Api.Tests.Services;

/// <summary>
///     Files of a backup and "Task" dialog: what is checked in the page sources (circle on
///     PBS backups only, a single dialog per action, relayed download, Task dialog opened everywhere instead of the log alone).
/// </summary>
[TestFixture]
public sealed class BackupFilesMarkupTests
{
    [Test]
    public void BackupsTab_ShouldOfferBrowsingOnPbsBackupsOnlyFirstOfTheRoundsAndGreyedWithTheTokenReason()
    {
        var tab = Read("Wilco.Web", "Pages", "Vms", "GuestBackupsTab.razor");
        var pair = tab[tab.IndexOf("<div class=\"bk-restore-pair\">", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(pair.IndexOf("BackupFileRules.IsBrowsable(backup)", StringComparison.Ordinal), Is.GreaterThan(0));
            Assert.That(pair.IndexOf("bk-files", StringComparison.Ordinal), Is.LessThan(pair.IndexOf("bk-restore-new", StringComparison.Ordinal)),
                "« Parcourir les fichiers » avant les deux restaurations");
            Assert.That(pair, Does.Contain("disabled=\"@(_Access.IsViewingAs || _FilesRefusal is not null)\"").And.Contain("title=\"@_FilesRefusal\""));
            Assert.That(tab, Does.Contain("GetBackupFilesAccessAsync").And.Contain("<GuestBackupFilesDialog"));
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
