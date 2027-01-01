using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Deletion of a VM with its PBS backups: only an unreadable datacenter that was writing to the same PBS, to the same
///     datastore and namespace, at its last read, makes the deletion uncertain.
/// </summary>
[TestFixture]
public sealed class PbsWriterSetTests
{
    private static PbsWriterSource Source(string dc, string server, string datastore, string ns = "", string[]? addresses = null, string? fingerprint = null, int? port = null) =>
        new(new PbsWriterDto { DatacenterId = dc, DatacenterName = dc, Storage = "pbs", Datastore = datastore, Namespace = ns, Server = server }, port, fingerprint)
            { Addresses = addresses };

    private static readonly PbsWriterSource _Own = Source("paris", "pbs.local", "main", "paris", ["192.0.2.10"]);

    /// <summary>Two datacenters, same datastore and namespace: is it the same PBS?</summary>
    private static readonly (string Case, PbsWriterSource Mine, PbsWriterSource Theirs, StorageMatch Expected)[] _Servers =
    [
        ("nom et adresse du même serveur", _Own, Source("lyon", "192.0.2.10", "main", "paris", ["192.0.2.10"]), StorageMatch.Same),
        ("deux noms, une adresse commune", _Own, Source("lyon", "pbs", "main", "paris", ["2001:db8::1", "192.0.2.10"]), StorageMatch.Same),
        ("adresses connues et différentes", _Own, Source("lyon", "192.0.2.20", "main", "paris", ["192.0.2.20"]), StorageMatch.Different),
        ("nom inconnu", _Own, Source("lyon", "pbs-lyon.local", "main", "paris"), StorageMatch.Unsure),
        ("empreintes différentes, adresses inconnues", _Own with { Fingerprint = "aa" }, Source("lyon", "192.0.2.10", "main", "paris", fingerprint: "bb"), StorageMatch.Different),
        ("même empreinte, écrite autrement", _Own with { Fingerprint = "aa" }, Source("lyon", "192.0.2.20", "main", "paris", ["192.0.2.20"], "AA"), StorageMatch.Same),
        ("une seule empreinte", _Own with { Fingerprint = "aa" }, Source("lyon", "192.0.2.10", "main", "paris", ["192.0.2.10"]), StorageMatch.Same),
        ("même nom, point final et majuscules", _Own, Source("lyon", "PBS.local.", "main", "paris"), StorageMatch.Same),
        ("autre port", _Own, Source("lyon", "192.0.2.10", "main", "paris", ["192.0.2.10"], port: 443), StorageMatch.Different),
        ("autre namespace", _Own, Source("lyon", "192.0.2.10", "main", "lyon", ["192.0.2.10"]), StorageMatch.Different),
        ("autre datastore", _Own, Source("lyon", "192.0.2.10", "autre", "paris", ["192.0.2.10"]), StorageMatch.Different)
    ];

    [Test]
    public void Compare_WhenTheServerIsWrittenDifferently_ShouldCompareTheAddressesAndDoubtWhenUnknown() =>
        Assert.Multiple(() =>
        {
            foreach (var (name, mine, theirs, expected) in _Servers)
            {
                Assert.That(PbsWriterSet.Compare(mine, theirs), Is.EqualTo(expected), name);
                Assert.That(PbsWriterSet.Compare(theirs, mine), Is.EqualTo(expected), name + " (dans l'autre sens)");
            }
        });

    [Test]
    public void PbsSharing_WhenAnotherServerNameIsUnknown_ShouldCountTheDatacenterAsADoubt()
    {
        var set = new PbsWriterSet([_Own, Source("lyon", "pbs-lyon.local", "main", "paris")], []);

        Assert.Multiple(() =>
        {
            Assert.That(set.PbsSharing("paris", "pbs")!.Alone, Is.False);
            Assert.That(set.PbsSharing("paris", "pbs")!.Unread, Is.EqualTo(new[] { "lyon" }));
            Assert.That(set.SharedWith(_Own), Is.EqualTo(new[] { "lyon" }));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt", WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt),
            ("WarningsFor_WhenTheUnreadDatacenterWroteToTheSameStore_ShouldKeepIt", WarningsFor_WhenTheUnreadDatacenterWroteToTheSameStore_ShouldKeepIt),
            ("WarningsFor_WhenTheUnreadDatacenterWasNeverRead_ShouldKeepItByPrudence", WarningsFor_WhenTheUnreadDatacenterWasNeverRead_ShouldKeepItByPrudence),
            ("PbsSharing_WhenAnotherDatacenterWasNeverRead_ShouldNotSayAlone", PbsSharing_WhenAnotherDatacenterWasNeverRead_ShouldNotSayAlone),
            ("SharedWith_WhenAnotherDatacenterWritesThere_ShouldNameItOnce", SharedWith_WhenAnotherDatacenterWritesThere_ShouldNameItOnce),
            ("SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen",
                SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen));

        void SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "PBS.local", "main", "paris")], []).SharesPbsStore("paris", "pbs"), Is.True, "même serveur, datastore, namespace");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs.local", "main", "lyon")], []).SharesPbsStore("paris", "pbs"), Is.False, "autre namespace");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs-lyon.local", "main", "paris", ["192.0.2.20"])], []).PbsSharing("paris", "pbs")!.Alone, Is.True, "autre serveur");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs.local", "main", "paris")], []).SharesPbsStore("paris", "nfs-backup"), Is.False, "pas un stockage pbs");
                Assert.That(new PbsWriterSet([_Own], []) { Unread = [new PbsUnreadDatacenter("lyon", "", [Source("lyon", "pbs.local", "main", "paris")])] }
                    .SharesPbsStore("paris", "pbs"), Is.True, "illisible, écrivait là à sa dernière lecture");
            });
        }

        void PbsSharing_WhenAnotherDatacenterWasNeverRead_ShouldNotSayAlone()
        {
            var never = new PbsWriterSet([_Own], []) { Unread = [new PbsUnreadDatacenter("lyon", "", null)] };
            Assert.Multiple(() =>
            {
                Assert.That(never.PbsSharing("paris", "pbs"), Is.Not.Null.And.Property(nameof(StorageSharing.Alone)).False);
                Assert.That(new PbsWriterSet([_Own], []).PbsSharing("paris", "pbs"), Is.Not.Null.And.Property(nameof(StorageSharing.Alone)).True);
                Assert.That(never.PbsSharing("paris", "nfs-backup"), Is.Null, "pas un stockage pbs");
            });
        }

        void SharedWith_WhenAnotherDatacenterWritesThere_ShouldNameItOnce() =>
            Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs.local", "main", "paris"), Source("metz", "pbs.local", "main", "metz")], []).SharedWith(_Own),
                Is.EqualTo(new[] { "lyon" }));

        void WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt()
        {
            var set = new PbsWriterSet([_Own], ["Lyon illisible"])
            {
                Unread = [new PbsUnreadDatacenter("lyon", "Lyon illisible", [Source("lyon", "pbs-lyon.local", "main", "paris", ["192.0.2.20"])])]
            };

            Assert.That(set.WarningsFor([_Own]), Is.Empty);
        }

        void WarningsFor_WhenTheUnreadDatacenterWroteToTheSameStore_ShouldKeepIt()
        {
            var set = new PbsWriterSet([_Own], ["Lyon illisible"])
            {
                Unread = [new PbsUnreadDatacenter("lyon", "Lyon illisible", [Source("lyon", "PBS.local", "main", "paris")])]
            };

            Assert.That(set.WarningsFor([_Own]), Is.EqualTo(new[] { "Lyon illisible" }));
        }

        void WarningsFor_WhenTheUnreadDatacenterWasNeverRead_ShouldKeepItByPrudence()
        {
            var set = new PbsWriterSet([_Own], ["Lyon illisible"]) { Unread = [new PbsUnreadDatacenter("lyon", "Lyon illisible", null)] };

            Assert.That(set.WarningsFor([_Own]), Is.EqualTo(new[] { "Lyon illisible" }));
        }
    }
}
