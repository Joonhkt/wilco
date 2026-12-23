using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>VMs of a scheduled backup: search, counted filters, "Tick all N".</summary>
[TestFixture]
public sealed class BackupJobPickRulesTests
{
    private static readonly GuestSummary[] _Guests =
    [
        Guest(100, "dev-sql-01"), Guest(101, "dev-web-01", "web"), Guest(102, "prod-web-01", "web", "prod"), Guest(103, "monitoring"),
        Guest(9000, "tpl-debian", template: true), Guest(101, "dev-web-01")
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Shown_WhenFiltered_ShouldKeepCheckedOrNeverBackedUp", Shown_WhenFiltered_ShouldKeepCheckedOrNeverBackedUp),
            ("Matching_WhenSearching_ShouldFindByNameNumberOrTagWithoutTemplates", Matching_WhenSearching_ShouldFindByNameNumberOrTagWithoutTemplates),
            ("Narrow_WhenFilteredByNodeTypeState_ShouldCumulateAndKeepUnknownIdsListed", Narrow_WhenFilteredByNodeTypeState_ShouldCumulateAndKeepUnknownIdsListed),
            ("Lines_WhenListingJobVms_ShouldGiveNameIdNodeAndFlagMissingOnes", Lines_WhenListingJobVms_ShouldGiveNameIdNodeAndFlagMissingOnes));

        void Narrow_WhenFilteredByNodeTypeState_ShouldCumulateAndKeepUnknownIdsListed()
        {
            var all = BackupJobPickRules.Matching(
                [Guest(100, "a"), Guest(101, "b", "pve-2", GuestType.Lxc, "stopped"), Guest(102, "c", "pve-2", GuestType.Qemu, "running"), Guest(9000, "tpl", template: true)], null);
            HashSet<string> none = [];
            Assert.Multiple(() =>
            {
                Assert.That(Ids(BackupJobPickRules.Narrow(all, none, new HashSet<GuestType>(), none)), Is.EqualTo(new[] { 100, 101, 102 }), "rien coché : tout");
                Assert.That(Ids(BackupJobPickRules.Narrow(all, new HashSet<string> { "pve-2" }, new HashSet<GuestType>(), none)), Is.EqualTo(new[] { 101, 102 }));
                Assert.That(Ids(BackupJobPickRules.Narrow(all, new HashSet<string> { "pve-2" }, new HashSet<GuestType> { GuestType.Lxc }, none)), Is.EqualTo(new[] { 101 }), "cumulés");
                Assert.That(Ids(BackupJobPickRules.Narrow(all, none, new HashSet<GuestType>(), new HashSet<string> { "running" })), Is.EqualTo(new[] { 100, 102 }));
                Assert.That(BackupJobPickRules.Missing([105, 101, 9000, 105, 7], _Guests), Is.EqualTo(new[] { 7, 105 }), "VM effacée : gardée dans la liste ; modèle : présent");
            });
        }

        void Lines_WhenListingJobVms_ShouldGiveNameIdNodeAndFlagMissingOnes()
        {
            var job = new BackupJobDto { Id = "j", Selection = BackupSelection.All, Excluded = [102, 105, 100] };
            Assert.Multiple(() =>
            {
                Assert.That(BackupJobRules.VmLines(job, _Guests), Is.EqualTo(new[] { "dev-sql-01 (100) · pve-node-01", "prod-web-01 (102) · pve-node-01", "VM 105 (introuvable)" }),
                    "une par ligne, dans l'ordre des n°");
                Assert.That(BackupJobRules.VmLines(new BackupJobDto { Id = "j", Selection = BackupSelection.VmIds, VmIds = [103] }, _Guests), Is.EqualTo(new[] { "monitoring (103) · pve-node-01" }));
                Assert.That(BackupJobRules.VmLines(new BackupJobDto { Id = "j", Selection = BackupSelection.Pool, Pool = "dev" }, _Guests), Is.Empty);
            });
        }

        void Shown_WhenFiltered_ShouldKeepCheckedOrNeverBackedUp()
        {
            var all = BackupJobPickRules.Matching(_Guests, null);
            var picked = new HashSet<int> { 100, 102 };
            var backups = new DatacenterBackupsDto
            {
                Guests = [new GuestBackupStatusDto { VmId = 100, LastBackup = DateTimeOffset.UnixEpoch }, new GuestBackupStatusDto { VmId = 101 }]
            };
            var never = BackupJobPickRules.NeverBackedUp(_Guests, backups);

            Assert.Multiple(() =>
            {
                Assert.That(Ids(BackupJobPickRules.Shown(all, BackupPickFilter.Checked, picked, never)), Is.EqualTo(new[] { 100, 102 }));
                Assert.That(Ids(BackupJobPickRules.Shown(all, BackupPickFilter.NeverBackedUp, picked, never)), Is.EqualTo(new[] { 101, 102, 103 }),
                    "sans date, ou absente de la lecture");
                Assert.That(BackupJobPickRules.NeverBackedUp(_Guests, new DatacenterBackupsDto { Error = "illisible" }), Is.Null);
                Assert.That(BackupJobPickRules.Shown(all, BackupPickFilter.NeverBackedUp, picked, null), Is.Empty, "lecture en échec : aucune");
                Assert.That(BackupJobPickRules.ToCheck(all, picked), Is.EqualTo(new[] { 101, 103 }), "« Cocher les 2 » : celles pas encore cochées");
            });
        }

        void Matching_WhenSearching_ShouldFindByNameNumberOrTagWithoutTemplates()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Ids(BackupJobPickRules.Matching(_Guests, "")), Is.EqualTo(new[] { 100, 101, 102, 103 }), "modèles écartés, une VM par n°");
                Assert.That(Ids(BackupJobPickRules.Matching(_Guests, "DEV")), Is.EqualTo(new[] { 100, 101 }), "nom, casse ignorée");
                Assert.That(Ids(BackupJobPickRules.Matching(_Guests, "103")), Is.EqualTo(new[] { 103 }), "n°");
                Assert.That(Ids(BackupJobPickRules.Matching(_Guests, "prod")), Is.EqualTo(new[] { 102 }), "tag ou nom");
                Assert.That(BackupJobPickRules.Matching(_Guests, "zabbix"), Is.Empty);
            });
        }
    }

    private static int[] Ids(IEnumerable<GuestSummary> guests) => [.. guests.Select(g => g.VmId)];

    private static GuestSummary Guest(int vmId, string name, params string[] tags) => Guest(vmId, name, false, tags);

    private static GuestSummary Guest(int vmId, string name, bool template, params string[] tags) => new()
    {
        DatacenterId = "dc", DatacenterName = "Lyon", Node = "pve-node-01", VmId = vmId, Name = name, Status = "running", IsTemplate = template,
        Tags = tags
    };

    private static GuestSummary Guest(int vmId, string name, string node, GuestType type, string status) => new()
    {
        DatacenterId = "dc", DatacenterName = "Lyon", Node = node, VmId = vmId, Name = name, Status = status, Type = type
    };
}
