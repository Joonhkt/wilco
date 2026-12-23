using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Core of the inventory rows: status, HA agent of the node, CPU and RAM indicators, key of a Docker host, file name.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class InventoryRowRulesTests
{
    private static GuestSummary Guest(string status, bool template = false) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris DC1", VmId = 100, Name = "web01", Status = status, IsTemplate = template, CpuCores = 4,
        CpuUsage = 0.25, MemTotal = 2L * 1024 * 1024 * 1024, MemUsed = 1024L * 1024 * 1024
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MeterActive_WhenStoppedOrTemplate_ShouldBeFalse", MeterActive_WhenStoppedOrTemplate_ShouldBeFalse),
            ("""StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone ("running", "bi-circle-fill", "running")""", () => StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone("running", "bi-circle-fill", "running")),
            ("""StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone ("stopped", "bi-square-fill", "stopped")""", () => StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone("stopped", "bi-square-fill", "stopped")),
            ("""StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone ("paused", "bi-pause-fill", "paused")""", () => StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone("paused", "bi-pause-fill", "paused")),
            ("""StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone ("suspended", "bi-pause-fill", "paused")""", () => StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone("suspended", "bi-pause-fill", "paused")),
            ("""StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone ("unknown", "bi-question-circle-fill", "unknown")""", () => StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone("unknown", "bi-question-circle-fill", "unknown")),
            ("""LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel ("active", "bi-shield-fill-check text-success", "actif")""", () => LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel("active", "bi-shield-fill-check text-success", "actif")),
            ("""LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel ("maintenance", "bi-shield-fill-exclamation text-warning", "maintenance (ses ressources sont déplacées)")""", () => LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel("maintenance", "bi-shield-fill-exclamation text-warning", "maintenance (ses ressources sont déplacées)")),
            ("""LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel ("idle", "bi-shield text-muted", "inactif (aucune ressource HA sur ce nœud)")""", () => LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel("idle", "bi-shield text-muted", "inactif (aucune ressource HA sur ce nœud)")),
            ("""LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel ("lost_agent_lock", "bi-shield-fill-x text-danger", "lost_agent_lock")""", () => LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel("lost_agent_lock", "bi-shield-fill-x text-danger", "lost_agent_lock")),
            ("CpuTitle_WhenRunning_ShouldGiveUsage", CpuTitle_WhenRunning_ShouldGiveUsage),
            ("RamTitle_WhenStopped_ShouldSayNoUsage", RamTitle_WhenStopped_ShouldSayNoUsage),
            ("DockerHostKey_WhenGiven_ShouldJoinDatacenterAndVmId", DockerHostKey_WhenGiven_ShouldJoinDatacenterAndVmId),
            ("""FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes ("Lyon Lab", "Lyon-Lab")""", () => FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes("Lyon Lab", "Lyon-Lab")),
            ("""FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes ("  Paris  DC1 ", "Paris-DC1")""", () => FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes("  Paris  DC1 ", "Paris-DC1")),
            ("""FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes ("a/b", "a-b")""", () => FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes("a/b", "a-b")));

        void MeterActive_WhenStoppedOrTemplate_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryRowRules.MeterActive(Guest("running")), Is.True);
                Assert.That(InventoryRowRules.MeterActive(Guest("stopped")), Is.False);
                Assert.That(InventoryRowRules.MeterActive(Guest("running", template: true)), Is.False);
            });
        }

        void StatusIcon_WhenStatusIsGiven_ShouldMatchItsTone(string status, string icon, string tone)
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryRowRules.StatusIcon(status), Is.EqualTo(icon));
                Assert.That(InventoryRowRules.StatusTone(status), Is.EqualTo(tone));
            });
        }

        void LrmIcon_WhenStateIsGiven_ShouldGiveIconAndLabel(string state, string icon, string label)
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryRowRules.LrmIcon(state), Is.EqualTo(icon));
                Assert.That(InventoryRowRules.LrmLabel(state), Is.EqualTo(label));
            });
        }

        void CpuTitle_WhenRunning_ShouldGiveUsage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryRowRules.CpuTitle(Guest("running")), Does.StartWith("CPU de web01 : 4 vCPU configurés, ").And.EndWith(" utilisés"));
                Assert.That(InventoryRowRules.CpuTitle(Guest("stopped")), Is.EqualTo("CPU de web01 : 4 vCPU configurés, à l'arrêt, pas d'usage"));
            });
        }

        void RamTitle_WhenStopped_ShouldSayNoUsage()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InventoryRowRules.RamTitle(Guest("stopped")), Does.StartWith("RAM de web01 : ").And.EndWith(" configurés, à l'arrêt, pas d'usage"));
                Assert.That(InventoryRowRules.RamTitle(Guest("running")), Does.StartWith("RAM de web01 : ").And.Contain(" utilisés ("));
            });
        }

        void DockerHostKey_WhenGiven_ShouldJoinDatacenterAndVmId() =>
            Assert.That(InventoryRowRules.DockerHostKey("dc1", 1234), Is.EqualTo("dc1\u001F1234"));

        void FileSafe_WhenNameHasSpacesOrInvalidChars_ShouldUseDashes(string name, string expected) =>
            Assert.That(InventoryRowRules.FileSafe(name), Is.EqualTo(expected));
    }
}
