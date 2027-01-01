using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Same share declared by two datacenters: what cannot be compared is a doubt, never a "no".</summary>
[TestFixture]
public sealed class StorageSharingRulesTests
{
    private static StorageLocation Nfs(string server, string? export) => new() { Type = "nfs", Server = server, Export = export };
    private static StorageLocation Cifs(string server, string? share, string? subdir = null) => new() { Type = "cifs", Server = server, Share = share, Subdir = subdir };
    private static StorageLocation Dir(string? path, bool shared = false) => new() { Type = "dir", Path = path, Shared = shared };
    private static StorageLocation Ceph(string? monitors = null, string? name = null, string? subdir = null) =>
        new() { Type = "cephfs", MonHost = monitors, FsName = name, Subdir = subdir, Shared = true };

    /// <summary>"nas" and "192.0.2.50" are the same machine, "unknown" does not resolve, any other pair is two machines.</summary>
    private static bool? SameHost(string a, string b) => a == "unknown" || b == "unknown" ? null : new HashSet<string> { a, b }.SetEquals(["nas", "192.0.2.50"]);

    private static IEnumerable<TestCaseData> Pairs()
    {
        yield return Case("NfsSameServerAndExport", Nfs(" NAS-1.example.org ", "/export/backup/"), Nfs("nas-1.example.org.", "/export/backup"), StorageMatch.Same);
        yield return Case("NfsNameAndAddress", Nfs("nas", "/export/backup"), Nfs("192.0.2.50", "/export/backup"), StorageMatch.Same);
        yield return Case("NfsUnresolvedServer", Nfs("unknown", "/export/backup"), Nfs("192.0.2.50", "/export/backup"), StorageMatch.Unsure);
        yield return Case("NfsOtherServer", Nfs("192.0.2.51", "/export/backup"), Nfs("192.0.2.50", "/export/backup"), StorageMatch.Different);
        yield return Case("NfsOtherExport", Nfs("nas", "/export/iso"), Nfs("nas", "/export/backup"), StorageMatch.Different);
        yield return Case("NfsOtherCase", Nfs("nas", "/Export/Backup"), Nfs("nas", "/export/backup"), StorageMatch.Different);
        yield return Case("NfsSubfolder", Nfs("nas", "/export"), Nfs("nas", "/export/backup"), StorageMatch.Unsure);
        yield return Case("NfsSamePrefixOtherFolder", Nfs("nas", "/export/back"), Nfs("nas", "/export/backup"), StorageMatch.Different);
        yield return Case("NfsVersion4Root", Nfs("nas", "/backup"), Nfs("nas", "/volume1/backup"), StorageMatch.Unsure);
        yield return Case("CifsCaseAndSlashes", Cifs("nas", "Backups", "/wilco/"), Cifs("NAS", "backups", "/Wilco"), StorageMatch.Same);
        yield return Case("CifsRoot", Cifs("nas", "backups", "/"), Cifs("nas", "backups"), StorageMatch.Same);
        yield return Case("CifsSubfolder", Cifs("nas", "backups", "/wilco"), Cifs("nas", "backups"), StorageMatch.Unsure);
        yield return Case("CifsOtherShare", Cifs("nas", "backups"), Cifs("nas", "iso"), StorageMatch.Different);
        yield return Case("NfsAndCifsOfTheSameFolder", Nfs("nas", "/volume1/backups"), Cifs("nas", "Backups"), StorageMatch.Unsure);
        yield return Case("NfsAndCifsOfAnotherFolder", Nfs("nas", "/volume1/iso"), Cifs("nas", "Backups"), StorageMatch.Different);
        yield return Case("CephFsOfTwoClusters", Ceph(), Ceph(), StorageMatch.Different);
        yield return Case("CephFsOfOneClusterAndItsClient", Ceph(), Ceph("192.0.2.1 192.0.2.2"), StorageMatch.Unsure);
        yield return Case("CephFsOfTheSameMonitors", Ceph("192.0.2.1:6789,192.0.2.2"), Ceph("192.0.2.2"), StorageMatch.Same);
        yield return Case("CephFsOfAnotherName", Ceph("192.0.2.1", "a"), Ceph("192.0.2.1", "b"), StorageMatch.Different);
        yield return Case("GlusterBySecondServer", new StorageLocation { Type = "glusterfs", Server = "g1", Server2 = "g2", Volume = "v" },
            new StorageLocation { Type = "glusterfs", Server = "g2", Volume = "v" }, StorageMatch.Same);
        yield return Case("LocalFolders", Dir("/var/lib/vz"), Dir("/var/lib/vz"), StorageMatch.Different);
        yield return Case("LocalFolderAndNas", Dir("/var/lib/vz"), Nfs("nas", "/export"), StorageMatch.Different);
        yield return Case("SharedFolderAndNas", Dir("/mnt/nas", true), Nfs("nas", "/export"), StorageMatch.Unsure);
        yield return Case("SharedFolders", Dir("/mnt/nas", true), Dir("/mnt/sauvegardes"), StorageMatch.Unsure);
        yield return Case("SameMountPoint", Dir("/mnt/nas"), Dir("/mnt/nas/"), StorageMatch.Unsure);
        yield return Case("TwoMountPoints", Dir("/mnt/disque1"), Dir("/mnt/disque2"), StorageMatch.Different);

        static TestCaseData Case(string name, StorageLocation a, StorageLocation b, StorageMatch expected) =>
            new TestCaseData(a, b, expected).SetName($"Compare_When{name}_ShouldBe{expected}");
    }

    [TestCaseSource(nameof(Pairs))]
    public void Compare(StorageLocation mine, StorageLocation other, StorageMatch expected) =>
        Assert.Multiple(() =>
        {
            Assert.That(StorageSharingRules.Compare(mine, other, SameHost), Is.EqualTo(expected));
            Assert.That(StorageSharingRules.Compare(other, mine, SameHost), Is.EqualTo(expected), "dans l'autre sens");
        });
}
