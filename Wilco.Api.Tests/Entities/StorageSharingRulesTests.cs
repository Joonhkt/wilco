using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Same NFS or CIFS share declared by two datacenters: key compared, never "shared" without server or path.</summary>
[TestFixture]
public sealed class StorageSharingRulesTests
{
    [Test]
    public void ShareKey_WhenSameNfsServerAndExportDifferentCase_ShouldMatch() =>
        Assert.That(StorageSharingRules.ShareKey("nfs", " NAS-1.example.org ", "/export/backup/", null, null),
            Is.EqualTo(StorageSharingRules.ShareKey("nfs", "nas-1.example.org", "/export/backup", null, null)).And.Not.Null);

    [Test]
    public void ShareKey_WhenOtherExportOrServer_ShouldNotMatch()
    {
        var key = StorageSharingRules.ShareKey("nfs", "192.0.2.50", "/export/backup", null, null);
        Assert.Multiple(() =>
        {
            Assert.That(StorageSharingRules.ShareKey("nfs", "192.0.2.50", "/export/iso", null, null), Is.Not.EqualTo(key));
            Assert.That(StorageSharingRules.ShareKey("nfs", "192.0.2.51", "/export/backup", null, null), Is.Not.EqualTo(key));
            Assert.That(StorageSharingRules.ShareKey("nfs", "192.0.2.50", "/Export/Backup", null, null), Is.Not.EqualTo(key), "chemin NFS sensible à la casse");
        });
    }

    [Test]
    public void ShareKey_WhenCifsShareAndSubdir_ShouldMatchIgnoringCaseAndSlashes()
    {
        var key = StorageSharingRules.ShareKey("cifs", "nas", null, "Backups", "/wilco/");
        Assert.Multiple(() =>
        {
            Assert.That(StorageSharingRules.ShareKey("cifs", "NAS", null, "backups", "/Wilco"), Is.EqualTo(key));
            Assert.That(StorageSharingRules.ShareKey("cifs", "nas", null, "backups", null), Is.Not.EqualTo(key), "autre sous-dossier");
            Assert.That(StorageSharingRules.ShareKey("cifs", "nas", null, "backups", "/"), Is.EqualTo(StorageSharingRules.ShareKey("cifs", "nas", null, "backups", null)));
            Assert.That(StorageSharingRules.ShareKey("nfs", "nas", "backups", null, null), Is.Not.EqualTo(key), "autre protocole");
        });
    }

    [Test]
    public void ShareKey_WhenDirOrAFieldIsMissing_ShouldBeNull() =>
        Assert.Multiple(() =>
        {
            Assert.That(StorageSharingRules.ShareKey("dir", "nas", "/export", null, null), Is.Null);
            Assert.That(StorageSharingRules.ShareKey("nfs", "", "/export", null, null), Is.Null);
            Assert.That(StorageSharingRules.ShareKey("nfs", "nas", " ", null, null), Is.Null);
            Assert.That(StorageSharingRules.ShareKey("cifs", "nas", null, null, "/x"), Is.Null);
            Assert.That(StorageSharingRules.ShareKey(null, "nas", "/export", null, null), Is.Null);
        });
}
