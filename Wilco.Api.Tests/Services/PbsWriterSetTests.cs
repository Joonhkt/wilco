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
    private static PbsWriterSource Source(string dc, string server, string datastore, string ns = "") =>
        new(new PbsWriterDto { DatacenterId = dc, DatacenterName = dc, Storage = "pbs", Datastore = datastore, Namespace = ns, Server = server }, null, null);

    private static readonly PbsWriterSource _Own = Source("paris", "pbs.local", "main", "paris");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt", WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt),
            ("WarningsFor_WhenTheUnreadDatacenterWroteToTheSameStore_ShouldKeepIt", WarningsFor_WhenTheUnreadDatacenterWroteToTheSameStore_ShouldKeepIt),
            ("WarningsFor_WhenTheUnreadDatacenterWasNeverRead_ShouldKeepItByPrudence", WarningsFor_WhenTheUnreadDatacenterWasNeverRead_ShouldKeepItByPrudence),
            ("SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen",
                SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen));

        void SharesPbsStore_WhenAnotherDatacenterWritesToTheSameStoreAndNamespace_ShouldBeTrueOnlyThen()
        {
            Assert.Multiple(() =>
            {
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "PBS.local", "main", "paris")], []).SharesPbsStore("paris", "pbs"), Is.True, "même serveur, datastore, namespace");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs.local", "main", "lyon")], []).SharesPbsStore("paris", "pbs"), Is.False, "autre namespace");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs-lyon.local", "main", "paris")], []).SharesPbsStore("paris", "pbs"), Is.False, "autre serveur");
                Assert.That(new PbsWriterSet([_Own, Source("lyon", "pbs.local", "main", "paris")], []).SharesPbsStore("paris", "nfs-backup"), Is.False, "pas un stockage pbs");
                Assert.That(new PbsWriterSet([_Own], []) { Unread = [new PbsUnreadDatacenter("lyon", "", [Source("lyon", "pbs.local", "main", "paris")])] }
                    .SharesPbsStore("paris", "pbs"), Is.True, "illisible, écrivait là à sa dernière lecture");
            });
        }

        void WarningsFor_WhenTheUnreadDatacenterWroteElsewhere_ShouldIgnoreIt()
        {
            var set = new PbsWriterSet([_Own], ["Lyon illisible"])
            {
                Unread = [new PbsUnreadDatacenter("lyon", "Lyon illisible", [Source("lyon", "pbs-lyon.local", "main", "paris")])]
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
