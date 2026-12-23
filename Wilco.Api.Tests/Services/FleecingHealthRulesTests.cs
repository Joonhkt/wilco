using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Fleecing: storage missing from a host" item of the Health page (pure cores FleecingRules.Gaps and HealthService.FleecingFinding),
///     rule of docs/sante.md: a host added later to the pool or the datacenter.
/// </summary>
[TestFixture]
public sealed class FleecingHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Cobalt", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    private static readonly NodeSummary[] _Nodes = [Node("pve1"), Node("pve2"), Node("pve3"), Node("pve4", "offline")];

    private static readonly GuestSummary[] _Guests = [Guest(101, "pve1", "dev"), Guest(102, "pve2", "dev"), Guest(103, "pve3", "dev"), Guest(104, "pve4")];

    private static NodeSummary Node(string name, string status = "online") => new() { DatacenterId = "dc", DatacenterName = "Cobalt", Name = name, Status = status };

    private static GuestSummary Guest(int vmId, string node, string? pool = null) =>
        new() { DatacenterId = "dc", DatacenterName = "Cobalt", VmId = vmId, Node = node, Pool = pool };

    private static StorageSummary Storage(string node, bool active = true) =>
        new() { DatacenterId = "dc", Storage = "fleecing", Node = node, Content = "images", Active = active, Type = "dir" };

    private static BackupJobDto Job(BackupSelection selection = BackupSelection.Pool, string? fleecing = "fleecing", bool enabled = true) =>
        new() { Id = "backup-1", Comment = "Pool Dev, nuit", Enabled = enabled, Selection = selection, Pool = "dev", FleecingStorage = fleecing };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FleecingFinding_WhenAHostLacksTheStorage_ShouldWarnAndLeaveTheGestureToWilco", FleecingFinding_WhenAHostLacksTheStorage_ShouldWarnAndLeaveTheGestureToWilco),
            ("Gaps_WhenAHostJoinedThePoolAfterTheBackup_ShouldListItAsAbsent", Gaps_WhenAHostJoinedThePoolAfterTheBackup_ShouldListItAsAbsent),
            ("Gaps_WhenTheStorageIsInactive_ShouldOnlyCountOnlineHosts", Gaps_WhenTheStorageIsInactive_ShouldOnlyCountOnlineHosts),
            ("FleecingFinding_WhenTheStorageIsOnlyInactive_ShouldPointToTheFolderNotToTheNodesList", FleecingFinding_WhenTheStorageIsOnlyInactive_ShouldPointToTheFolderNotToTheNodesList));

        void FleecingFinding_WhenAHostLacksTheStorage_ShouldWarnAndLeaveTheGestureToWilco()
        {
            StorageSummary[] storages = [Storage("pve1"), Storage("pve2")];

            var finding = HealthService.FleecingFinding(_Dc, Job(), _Guests, _Nodes, storages);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.BackupFleecing));
                Assert.That(finding.Subject, Is.EqualTo("backup-1"), "une alerte par sauvegarde, ignorable seule");
                Assert.That(finding.Title, Does.Contain("Pool Dev, nuit").And.Contain("fleecing").And.Contain("pve3"));
                Assert.That(finding.Detail, Does.Not.Contain("pvesm"), "Wilco fait le geste (Régler), l'utilisateur ne tape rien");
                Assert.That(finding.Items.Select(i => i.Label), Is.EqualTo(new[] { "pve3" }));
                Assert.That(finding.Link, Is.EqualTo(AppLinks.Datacenter("dc", "backups")));
                Assert.That(HealthService.FleecingFinding(_Dc, Job(), _Guests, _Nodes, [.. storages, Storage("pve3")]), Is.Null);
            });
        }

        void Gaps_WhenAHostJoinedThePoolAfterTheBackup_ShouldListItAsAbsent()
        {
            StorageSummary[] storages = [Storage("pve1"), Storage("pve2")];

            Assert.Multiple(() =>
            {
                Assert.That(FleecingRules.Gaps(Job(), _Guests, _Nodes, storages), Is.EqualTo(new[] { new FleecingGapDto("pve3", false) }));
                Assert.That(FleecingRules.Gaps(Job(), _Guests, _Nodes, [.. storages, Storage("pve3")]), Is.Empty);
                Assert.That(FleecingRules.Gaps(Job(fleecing: null), _Guests, _Nodes, storages), Is.Empty, "sans fleecing");
                Assert.That(FleecingRules.Gaps(Job(fleecing: ""), _Guests, _Nodes, storages), Is.Empty, "fleecing sans stockage nommé");
                Assert.That(FleecingRules.Gaps(Job(enabled: false), _Guests, _Nodes, storages), Is.Empty, "désactivée : signalée à part");
            });
        }

        void Gaps_WhenTheStorageIsInactive_ShouldOnlyCountOnlineHosts()
        {
            StorageSummary[] storages = [Storage("pve1"), Storage("pve2", active: false), Storage("pve3"), Storage("pve4", active: false)];

            Assert.That(FleecingRules.Gaps(Job(BackupSelection.All), _Guests, _Nodes, storages), Is.EqualTo(new[] { new FleecingGapDto("pve2", true) }),
                "nœud hors ligne : signalé ailleurs");
        }

        void FleecingFinding_WhenTheStorageIsOnlyInactive_ShouldPointToTheFolderNotToTheNodesList()
        {
            var finding = HealthService.FleecingFinding(_Dc, Job(), _Guests, _Nodes, [Storage("pve1"), Storage("pve2"), Storage("pve3", active: false)]);

            Assert.That(finding!.Detail, Does.Not.Contain("pvesm").And.Contain("dossier"));
        }
    }
}
