using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Confirmation of "Delete": the name of a VM, "supprimer N VM" for several.</summary>
[TestFixture]
public sealed class GuestDeleteRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LiveState_WhenTheInventoryLagsBehindProxmox_ShouldTrustTheLiveStatus", LiveState_WhenTheInventoryLagsBehindProxmox_ShouldTrustTheLiveStatus),
            ("UnseenBackups_WhenABackupWasMadeAfterTheWindow_ShouldNameItOnly", UnseenBackups_WhenABackupWasMadeAfterTheWindow_ShouldNameItOnly),
            ("JobsWarning_WhenBackupJobsTakeTheVm_ShouldNameThemDisabledOnesIncluded", JobsWarning_WhenBackupJobsTakeTheVm_ShouldNameThemDisabledOnesIncluded),
            ("Confirmed_WhenSeveralVmsAreDeleted_ShouldAskTheFullSentenceNotTheNumber", Confirmed_WhenSeveralVmsAreDeleted_ShouldAskTheFullSentenceNotTheNumber),
            ("NextStop_ShouldRetryUntilTheAttemptsAreSpentThenGiveUp", NextStop_ShouldRetryUntilTheAttemptsAreSpentThenGiveUp),
            ("BackupsProblem_WhenNothingToDeleteOrAllRead_ShouldLetItGo", BackupsProblem_WhenNothingToDeleteOrAllRead_ShouldLetItGo),
            ("ForcedStopAttempts_ShouldStayBetweenOneAndTen", ForcedStopAttempts_ShouldStayBetweenOneAndTen),
            ("StopAttempts_ShouldTryTheCleanShutdownFirstUnlessTheStopIsForcedRightAway", StopAttempts_ShouldTryTheCleanShutdownFirstUnlessTheStopIsForcedRightAway),
            ("StopNote_ShouldSayTheCleanShutdownThenForcedAfterTheWaitOrTheRiskWhenForcedRightAway", StopNote_ShouldSayTheCleanShutdownThenForcedAfterTheWaitOrTheRiskWhenForcedRightAway),
            ("StopFailedMessage_ShouldAddTheProxmoxReasonWhenKnown", StopFailedMessage_ShouldAddTheProxmoxReasonWhenKnown),
            ("BackupsProblem_WhenAnotherDatacenterStoragesUnreadable_ShouldRefuseToDeleteTheGroup", BackupsProblem_WhenAnotherDatacenterStoragesUnreadable_ShouldRefuseToDeleteTheGroup));


        void LiveState_WhenTheInventoryLagsBehindProxmox_ShouldTrustTheLiveStatus()
        {
            // VM back from migration, running in Proxmox, still "stopped" in the inventory.
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.LiveState("running", "running", "stopped"), Is.EqualTo((true, false)));
                Assert.That(GuestDeleteRules.LiveState("stopped", null, "running"), Is.EqualTo((false, false)), "arrêtée depuis");
                Assert.That(GuestDeleteRules.LiveState("running", "paused", "running"), Is.EqualTo((true, true)), "en pause : tourne encore");
                Assert.That(GuestDeleteRules.LiveState(null, null, "running"), Is.EqualTo((true, false)), "illisible : l'inventaire");
            });
        }
        void JobsWarning_WhenBackupJobsTakeTheVm_ShouldNameThemDisabledOnesIncluded()
        {
            var guest = new GuestSummary { DatacenterId = "dc", DatacenterName = "Paris", VmId = 104, Name = "web01", Node = "pve1", Pool = "Prod" };
            BackupJobDto Job(string id, bool enabled, BackupSelection selection, params int[] vmIds) =>
                new() { Id = id, Enabled = enabled, Selection = selection, VmIds = vmIds, Pool = "Prod", Comment = id };

            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.JobsWarning(guest, [Job("nuit", true, BackupSelection.VmIds, 104)]),
                    Is.EqualTo("web01 est dans la sauvegarde programmée, elle en sera retirée : « nuit »"));
                Assert.That(GuestDeleteRules.JobsWarning(guest, [Job("nuit", true, BackupSelection.VmIds, 104), Job("off", false, BackupSelection.Pool)]),
                    Is.EqualTo("web01 est dans les sauvegardes programmées, elle en sera retirée :\n« nuit »\n« off »"), "une désactivée la garde aussi");
                Assert.That(GuestDeleteRules.JobsWarning(guest, [Job("autre", true, BackupSelection.VmIds, 105)]), Is.Null);
                Assert.That(GuestDeleteRules.JobsWarning(guest, [Job("tout sauf", true, BackupSelection.All)]), Is.Null, "« toutes sauf … » : le job ne change pas");
            });
        }

        void Confirmed_WhenSeveralVmsAreDeleted_ShouldAskTheFullSentenceNotTheNumber()
        {
            string[] six = ["a", "b", "c", "d", "e", "f"];

            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.ConfirmText(six), Is.EqualTo("supprimer 6 VM"));
                Assert.That(GuestDeleteRules.Confirmed("6", six), Is.False, "trop court pour un geste définitif");
                Assert.That(GuestDeleteRules.Confirmed(" Supprimer 6 vm ", six), Is.True);
                Assert.That(GuestDeleteRules.Confirmed("compta2", ["compta2"]), Is.True);
                Assert.That(GuestDeleteRules.Confirmed("COMPTA2", ["compta2"]), Is.True, "casse libre, règle commune");
            });
        }

        void NextStop_ShouldRetryUntilTheAttemptsAreSpentThenGiveUp() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.NextStop(1, 3, stopped: false), Is.EqualTo(StopDecision.Retry));
                Assert.That(GuestDeleteRules.NextStop(2, 3, stopped: true), Is.EqualTo(StopDecision.Done), "succès au 2e essai");
                Assert.That(GuestDeleteRules.NextStop(3, 3, stopped: false), Is.EqualTo(StopDecision.GiveUp), "échec après N essais");
                Assert.That(GuestDeleteRules.NextStop(1, 1, stopped: false), Is.EqualTo(StopDecision.GiveUp));
            });

        void BackupsProblem_WhenNothingToDeleteOrAllRead_ShouldLetItGo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.BackupsProblem([Group()], []), Is.Null);
                Assert.That(GuestDeleteRules.BackupsProblem([Group(exists: false)], ["Stockages de Lyon illisibles"]), Is.Null, "aucun groupe à supprimer");
                Assert.That(GuestDeleteRules.BackupsProblem([Group(collisions: ["Lyon (inventaire illisible)"])], []), Does.Contain("Lyon"));
            });
        }

        void ForcedStopAttempts_ShouldStayBetweenOneAndTen() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.ForcedStopAttempts(0), Is.EqualTo(1));
                Assert.That(GuestDeleteRules.ForcedStopAttempts(3), Is.EqualTo(3));
                Assert.That(GuestDeleteRules.ForcedStopAttempts(99), Is.EqualTo(10));
            });

        void StopAttempts_ShouldTryTheCleanShutdownFirstUnlessTheStopIsForcedRightAway() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.StopAttempts(forceNow: false), Is.EqualTo(new[] { PowerAction.Shutdown, PowerAction.Stop }), "arrêt propre, puis forcé s'il échoue");
                Assert.That(GuestDeleteRules.StopAttempts(forceNow: true), Is.EqualTo(new[] { PowerAction.Stop }), "« Forcer l'arrêt tout de suite » : jamais de shutdown");
            });

        void StopNote_ShouldSayTheCleanShutdownThenForcedAfterTheWaitOrTheRiskWhenForcedRightAway() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.StopNote(forceNow: false, gracefulSeconds: 30), Is.EqualTo("Arrêt propre, puis forcé au bout de 30 s."));
                Assert.That(GuestDeleteRules.StopNote(forceNow: true, gracefulSeconds: 30), Does.Contain("données pas encore écrites sont perdues"));
            });

        void StopFailedMessage_ShouldAddTheProxmoxReasonWhenKnown() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.StopFailedMessage("web", "can't lock file got timeout"), Does.Contain("got timeout"));
                Assert.That(GuestDeleteRules.StopFailedMessage("web", null), Does.Not.Contain("("));
            });

        void BackupsProblem_WhenAnotherDatacenterStoragesUnreadable_ShouldRefuseToDeleteTheGroup()
        {
            // Lyon unreachable: if it writes to the same namespace, its vm/100 shares the group; the collision cannot be seen.
            var problem = GuestDeleteRules.BackupsProblem([Group()], ["Stockages de Lyon illisibles (droit Datastore.Audit) : délai dépassé"]);

            Assert.That(problem, Does.Contain("Lyon"));
        }

        void UnseenBackups_WhenABackupWasMadeAfterTheWindow_ShouldNameItOnly()
        {
            // Never a backup the person has not seen; one that has since disappeared (prune) does not matter.
            static GuestDeleteItemDto Vm(params string[] volIds) => new()
            {
                DatacenterId = "dc", VmId = 101, Name = "web", Type = GuestType.Qemu,
                FileBackups = [.. volIds.Select(v => new BackupDto { VolId = v, Storage = "nas" })]
            };
            var seen = GuestDeleteRules.BackupKeys([Vm("nas:backup/a")]);
            Assert.Multiple(() =>
            {
                Assert.That(GuestDeleteRules.UnseenBackups(seen, [Vm("nas:backup/a")]), Is.Empty, "même liste");
                Assert.That(GuestDeleteRules.UnseenBackups(seen, [Vm("nas:backup/a", "nas:backup/b")]), Has.Count.EqualTo(1), "faite entre-temps : refusé");
                Assert.That(GuestDeleteRules.UnseenBackups(seen, [Vm()]), Is.Empty, "disparue depuis : rien d'autre ne part");
                Assert.That(GuestDeleteRules.UnseenBackups([], [Vm("nas:backup/a")]), Has.Count.EqualTo(1), "liste non envoyée : refusé");
            });
        }
    }

    private static GuestPbsGroupDto Group(bool exists = true, IReadOnlyList<string>? collisions = null) => new()
    {
        Storage = "pbs", Datastore = "backups", Namespace = "paris", Group = "vm/100", Exists = exists, Collisions = collisions ?? []
    };
}
