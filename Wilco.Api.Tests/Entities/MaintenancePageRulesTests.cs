using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Pure cores around maintenance: copied firewall put back as before, remaining corosync links, blocked step of the plan, unreadable
///     VM of the version upgrade, "at the end of" of a modified schedule, "Run" of the cluster after a failed plan,
///     bounded wait for a restarting host, English labels (PBS, identity preparation).
/// </summary>
[TestFixture]
public sealed class MaintenancePageRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UndoFirewall_WhenOptionsWereCopied_ShouldRestoreAllOptions", UndoFirewall_WhenOptionsWereCopied_ShouldRestoreAllOptions),
            ("RemoveLink2Of3_ShouldCiteLinks0And1", RemoveLink2Of3_ShouldCiteLinks0And1),
            ("RemoveLink1Of2_ShouldSayTheBackupPathIsLost", RemoveLink1Of2_ShouldSayTheBackupPathIsLost),
            ("Phone_ImpossibleStep_ShouldSayStuckInTheHeader", Phone_ImpossibleStep_ShouldSayStuckInTheHeader),
            ("DistUpgrade_WhenAVmIsUnreadable_ShouldListItWithItsReason", DistUpgrade_WhenAVmIsUnreadable_ShouldListItWithItsReason),
            ("WhenClear_WhenEditingASchedule_ShouldKeepTheScheduledHour", WhenClear_WhenEditingASchedule_ShouldKeepTheScheduledHour),
            ("ClusterBlocked_WhenPlanFails_ShouldBlockLaunch", ClusterBlocked_WhenPlanFails_ShouldBlockLaunch),
            ("RebootWatch_WhenHostNeverReturns_ShouldGiveUpAfterTheLimit", RebootWatch_WhenHostNeverReturns_ShouldGiveUpAfterTheLimit),
            ("MatchLabel_WhenEnglish_ShouldUseTheScreenLabel", MatchLabel_WhenEnglish_ShouldUseTheScreenLabel),
            ("PbsIdentityPrep_WhenEnglish_ShouldHaveEnglishComments", PbsIdentityPrep_WhenEnglish_ShouldHaveEnglishComments),
            ("GuestOnNode_WhenEnglish_ShouldNotSaySur", GuestOnNode_WhenEnglish_ShouldNotSaySur));

        // "Copy" then "Cancel": each copied option takes its value back, an option absent before is removed.
        void UndoFirewall_WhenOptionsWereCopied_ShouldRestoreAllOptions()
        {
            var previous = NodeFirewallUndoRules.Previous(["enable", "nftables", "protection_synflood", "log_level_in"],
                new Dictionary<string, string> { ["enable"] = "0", ["log_level_in"] = "info" });
            var allowed = new HashSet<string>(["enable", "nftables", "protection_synflood", "log_level_in"], StringComparer.Ordinal);
            var form = NodeFirewallUndoRules.Restore(previous, wasEnabled: false, allowed);
            // Values coming from the browser: a key the copy does not set ("delete", "digest", other) is never written.
            var forged = NodeFirewallUndoRules.Restore(new Dictionary<string, string?> { ["digest"] = "x", ["delete"] = "enable", ["policy_in"] = "ACCEPT", ["nftables"] = null },
                wasEnabled: true, allowed);
            Assert.Multiple(() =>
            {
                Assert.That(previous.Keys, Is.EquivalentTo(new[] { "nftables", "protection_synflood", "log_level_in" }), "« enable » à part (WasEnabled)");
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("enable", "0")));
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("log_level_in", "info")), "valeur d'avant remise");
                Assert.That(form, Does.Contain(new KeyValuePair<string, string?>("delete", "nftables,protection_synflood")), "absentes avant : retirées");
                Assert.That(forged, Is.EqualTo(new[] { new KeyValuePair<string, string?>("enable", "1"), new KeyValuePair<string, string?>("delete", "nftables") }),
                    "seules les options de la copie, jamais digest, delete ou policy_in");
                Assert.That(NodeFirewallUndoRules.Restore(null, wasEnabled: true, allowed), Is.EqualTo(new[] { new KeyValuePair<string, string?>("enable", "1") }),
                    "ancienne demande sans valeurs d'avant : l'activation seule, comme avant");
            });
        }

        void RemoveLink2Of3_ShouldCiteLinks0And1()
        {
            CorosyncLinkDto[] links = [Link(0, 3), Link(1, null), Link(2, 3)];
            Assert.Multiple(() =>
            {
                Assert.That(CorosyncLinkRemoval.RemainingText(links, 2), Is.EqualTo("lien 0 (3 nœuds joignables), lien 1 (non lu)"));
                Assert.That(CorosyncLinkRemoval.BackupLost(links, 2), Is.Null, "un autre lien reste : pas de chemin de secours perdu");
            });
        }

        void RemoveLink1Of2_ShouldSayTheBackupPathIsLost() =>
            Assert.That(CorosyncLinkRemoval.BackupLost([Link(0, 3), Link(1, 3)], 1), Does.Contain("lien 0"));

        // Impossible step with no stop offered: flagged in the header, on phone as on computer.
        void Phone_ImpossibleStep_ShouldSayStuckInTheHeader()
        {
            var step = new ClusterPlanStepDto { Number = 1, Node = "pve1", Verdict = ClusterPlanVerdict.Impossible };
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPlanQuestionRules.ShowsStuck(step), Is.True);
                Assert.That(ClusterPlanQuestionRules.ShowsStuck(step with { Verdict = ClusterPlanVerdict.Feasible, RamUnreadable = true }), Is.True);
                Assert.That(ClusterPlanQuestionRules.ShowsStuck(step with { Verdict = ClusterPlanVerdict.Feasible }), Is.False);
            });
        }

        void DistUpgrade_WhenAVmIsUnreadable_ShouldListItWithItsReason()
        {
            var state = DistUpgradeRules.Unreadable(new GuestTarget { DatacenterId = "dc", VmId = 103 }, "agent muet");
            Assert.That((state.VmId, state.Name, state.Blocked), Is.EqualTo((103, "VM 103", "agent muet")), "listée, bloquée avec son motif");
        }

        void WhenClear_WhenEditingASchedule_ShouldKeepTheScheduledHour()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.WhenClear(transientRefusal: true, editingSchedule: true), Is.False, "modification : l'heure programmée reste");
                Assert.That(MaintenanceScheduleRules.WhenClear(transientRefusal: true, editingSchedule: false), Is.True);
                Assert.That(MaintenanceScheduleRules.WhenClear(transientRefusal: false, editingSchedule: false), Is.False);
            });
        }

        void ClusterBlocked_WhenPlanFails_ShouldBlockLaunch()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ClusterBlocked(null, "plan illisible", null, null), Is.EqualTo("plan illisible"));
                Assert.That(MaintenanceWizardStepRules.ClusterBlocked(null, null, null, null), Is.Null);
                Assert.That(MaintenanceWizardStepRules.ClusterBlocked("aperçu", "plan illisible", null, "arrivée"), Is.EqualTo("aperçu"));
                Assert.That(MaintenanceWizardStepRules.ClusterBlocked(null, null, null, "arrivée"), Is.EqualTo("arrivée"));
            });
        }

        void RebootWatch_WhenHostNeverReturns_ShouldGiveUpAfterTheLimit()
        {
            var since = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(NodeRebootWatch.GaveUp(since, since.AddMinutes(19), TimeSpan.FromMinutes(20)), Is.False);
                Assert.That(NodeRebootWatch.GaveUp(since, since.AddMinutes(20), TimeSpan.FromMinutes(20)), Is.True);
            });
        }

        void MatchLabel_WhenEnglish_ShouldUseTheScreenLabel()
        {
            using var _ = new CultureScope("en");
            Assert.That((PbsContentRules.MatchLabel(PbsMatchKind.Orphan), PbsContentRules.MatchLabel(PbsMatchKind.Unread)), Is.EqualTo(("Orphaned", "Cannot tell")),
                "libellé de l'écran, jamais le nom interne (Unread)");
        }

        void PbsIdentityPrep_WhenEnglish_ShouldHaveEnglishComments()
        {
            using var _ = new CultureScope("en");
            var lines = PbsIdentityPrep.Build();
            Assert.Multiple(() =>
            {
                Assert.That(lines.All(l => l.Comment.StartsWith('#')), Is.True);
                Assert.That(string.Join('\n', lines.Select(l => l.Comment + l.Command)), Does.Not.Contain("comptes").And.Not.Contain("création"));
            });
        }

        void GuestOnNode_WhenEnglish_ShouldNotSaySur()
        {
            using var _ = new CultureScope("en");
            Assert.That(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Maintenance_GuestOnNode, "web01", 101, "node2"),
                Is.EqualTo("web01 (101) on node2"));
        }
    }

    private static CorosyncLinkDto Link(int number, int? reachable) => new() { Number = number, Reachable = reachable };
}
