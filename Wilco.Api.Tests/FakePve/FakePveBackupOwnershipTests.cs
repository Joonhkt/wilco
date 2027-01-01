using Entities.Models;
using Wilco.Api.Portail;
using Wilco.Api.Tests.Portail;
using Wilco.Connecteur.Zone;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake Proxmox and restore window of the portal: the VMs carry "meta: ctime" in the real format and later
///     backups, and two fake datacenters share no PBS snapshot (the ownership rule hides shared ones); the
///     demo can therefore offer restorable backups.
/// </summary>
[TestFixture]
public sealed class FakePveBackupOwnershipTests
{
    private const string Node = "pve-node-01";

    private static FakePveState State(string cluster) =>
        new(new FakePveOptions { ClusterName = cluster, Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

    private static List<Dictionary<string, object?>> PbsBackups(FakePveState state) =>
        [.. ((IEnumerable<Dictionary<string, object?>>)state.StorageContentData(Node, "pbs", "backup", null))];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Config_WhenAQemuGuest_ShouldCarryTheRealMetaOlderThanItsSeededBackups", Config_WhenAQemuGuest_ShouldCarryTheRealMetaOlderThanItsSeededBackups),
            ("Seed_WhenSeveralFakeDatacenters_ShouldNotShareAnyPbsSnapshot", Seed_WhenSeveralFakeDatacenters_ShouldNotShareAnyPbsSnapshot),
            ("Backups_WhenTwoFakeDatacentersSeedTheSameVmNumber_ShouldStayProposableByThePortalRule", Backups_WhenTwoFakeDatacentersSeedTheSameVmNumber_ShouldStayProposableByThePortalRule),
            ("Backup_WhenTwoAreMadeInTheSameSecond_ShouldGiveTwoVolumes", Backup_WhenTwoAreMadeInTheSameSecond_ShouldGiveTwoVolumes),
            ("Plan_WhenNamespacesDiffer_ShouldGiveDifferentBackupInstants", Plan_WhenNamespacesDiffer_ShouldGiveDifferentBackupInstants));

        void Config_WhenAQemuGuest_ShouldCarryTheRealMetaOlderThanItsSeededBackups()
        {
            var state = State("pve-paris");
            var backups = PbsBackups(state);
            Assert.That(backups, Is.Not.Empty);
            foreach (var backup in backups)
            {
                var vmId = (int)backup["vmid"]!;
                if (state.Resources().FirstOrDefault(r => r["type"] is "qemu" && (int)r["vmid"]! == vmId) is not { } guest)
                    continue;
                var meta = state.Config(state.Guest((string)guest["node"]!, "qemu", vmId))["meta"];
                Assert.Multiple(() =>
                {
                    Assert.That(meta, Does.Match(@"^creation-qemu=\d+\.\d+\.\d+,ctime=\d+$"), $"VM {vmId} : format réel");
                    Assert.That(CatalogueVm.CreationDeMeta(meta)!.Value.ToUnixTimeSeconds(), Is.LessThan((long)backup["ctime"]!), $"VM {vmId} : créée avant sa sauvegarde");
                });
            }
        }

        void Seed_WhenSeveralFakeDatacenters_ShouldNotShareAnyPbsSnapshot()
        {
            var keys = new[] { "pve-paris", "pve-lyon", "pve-demo" }
                .Select(cluster => PbsBackups(State(cluster)).Select(b => SauvegardesServeur.Cle((string)b["volid"]!)!).ToHashSet(StringComparer.Ordinal)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(keys, Has.All.Not.Empty);
                Assert.That(keys[0].Intersect(keys[1]).Concat(keys[0].Intersect(keys[2])).Concat(keys[1].Intersect(keys[2])), Is.Empty, "aucun instantané commun");
            });
        }

        void Backups_WhenTwoFakeDatacentersSeedTheSameVmNumber_ShouldStayProposableByThePortalRule()
        {
            var vm = VuesPortailTests.Vm(101, "alpha");
            var paris = State("pve-paris");
            var lyon = State("pve-lyon");
            var copies = new List<BackupCopyDto>();
            foreach (var (state, datacenter) in new[] { (paris, vm.DatacenterId), (lyon, "dc2") })
            {
                copies.AddRange(PbsBackups(state).Select(b => new BackupCopyDto(datacenter, (int)b["vmid"]!, DateTimeOffset.FromUnixTimeSeconds((long)b["ctime"]!), (long)b["size"]!,
                    "pbs", (string)b["volid"]!)));
            }

            var node = (string)paris.Resources().First(r => r["type"] is "qemu" && (int)r["vmid"]! == 101)["node"]!;
            var creation = new GuestCreation(null, CatalogueVm.CreationDeMeta(paris.Config(paris.Guest(node, "qemu", 101))["meta"]));
            var proposable = SauvegardesServeur.De(copies, vm, creation, TimeSpan.FromSeconds(60), SauvegardesServeur.Partagees(copies)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(copies.Count(c => c.VmId == 101), Is.EqualTo(2), "la VM 101 sauvegardée dans les deux faux datacenters");
                Assert.That(SauvegardesServeur.Partagees(copies), Is.Empty);
                Assert.That(proposable, Is.Not.Empty, "au moins une sauvegarde restaurable");
                Assert.That(SauvegardesServeur.Masquees(copies, vm, creation, TimeSpan.FromSeconds(60), SauvegardesServeur.Partagees(copies)), Is.Zero);
            });
        }

        // A volume "that was not there before" is how a relocation finds the backup it just made.
        void Backup_WhenTwoAreMadeInTheSameSecond_ShouldGiveTwoVolumes()
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
            var guest = state.Resources().First(r => r["type"] is "qemu");
            var (node, vmId) = ((string)guest["node"]!, (int)guest["vmid"]!);
            var before = PbsBackups(state).Count(b => (int)b["vmid"]! == vmId);

            for (var i = 0; i < 3; i++)
            {
                state.Backup(node, vmId, "pbs", null, false);
                state.Resources();
            }

            var volumes = PbsBackups(state).Where(b => (int)b["vmid"]! == vmId).Select(b => (string)b["volid"]!).ToList();
            Assert.That(volumes, Has.Count.EqualTo(before + 3).And.Unique);
        }

        void Plan_WhenNamespacesDiffer_ShouldGiveDifferentBackupInstants()
        {
            var now = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
            var paris = FakeBackupPlan.Times(101, 0, now, "pve-paris");
            var lyon = FakeBackupPlan.Times(101, 0, now, "pve-lyon");
            var metz = FakeBackupPlan.Times(101, 0, now, "pve-metz");

            Assert.Multiple(() =>
            {
                Assert.That(paris, Is.EqualTo(FakeBackupPlan.Times(101, 0, now)), "Paris : les instants d'avant ne bougent pas");
                Assert.That(paris.Intersect(lyon).Concat(paris.Intersect(metz)).Concat(lyon.Intersect(metz)), Is.Empty);
                Assert.That((lyon[0] - paris[0]).TotalSeconds, Is.EqualTo(1));
            });
        }
    }

    [Test]
    public void NewVm_WhenCreatedThroughTheApi_ShouldCarryACreationOfNow()
    {
        var state = State("pve-paris");
        var form = new Dictionary<string, string> { ["vmid"] = "1990", ["name"] = "nouvelle" };
        var before = DateTimeOffset.UtcNow.AddSeconds(-2);

        state.CreateVm(Node, 1990, form);
        var meta = state.Config(state.Guest(Node, "qemu", 1990))["meta"];

        Assert.That(CatalogueVm.CreationDeMeta(meta)!.Value, Is.GreaterThanOrEqualTo(before.AddSeconds(-1)).And.LessThanOrEqualTo(DateTimeOffset.UtcNow.AddSeconds(2)));
    }
}
