using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboFleetTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.FromHours(2));

    private static LaboVmDto Vm(string status) => new() { VmId = 100, Name = "vm", Status = status };

    private static LaboEnvironmentDto Env(string name, LaboState state = LaboState.Ready, string[]? vms = null, string owner = "julie", string ownerName = "Julie Martin",
        string model = "Combo client / serveur", int? vlan = null, int expiresInDays = 10, long memoryMb = 6144) => new()
    {
        Id = name,
        Name = name,
        State = state,
        OwnerId = owner,
        OwnerName = ownerName,
        ModelName = model,
        VlanTag = vlan,
        ExpiresAt = _Now.AddDays(expiresInDays),
        MemoryMb = memoryMb,
        Vms = (vms ?? ["running"]).Select(Vm).ToList()
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Filter_WhenSearching_ShouldLookInNameOwnerModelAndVlanIgnoringCaseAndAccents", Filter_WhenSearching_ShouldLookInNameOwnerModelAndVlanIgnoringCaseAndAccents),
            ("Filter_WhenStatusOwnerAndSearchAreSet_ShouldKeepTheMatchingOnes", Filter_WhenStatusOwnerAndSearchAreSet_ShouldKeepTheMatchingOnes),
            ("Attention_ShouldPutFailedThenExpiredFirstThenTheNearestExpiry", Attention_ShouldPutFailedThenExpiredFirstThenTheNearestExpiry),
            ("Counts_ShouldGiveEveryStatusEvenEmpty", Counts_ShouldGiveEveryStatusEvenEmpty),
            ("Owners_ShouldBeDistinctAndSortedByName", Owners_ShouldBeDistinctAndSortedByName),
            ("Expiry_WhenExpired_ShouldSayExpired", Expiry_WhenExpired_ShouldSayExpired),
            ("Totals_ShouldSumEnvironmentsVmsAndMemory", Totals_ShouldSumEnvironmentsVmsAndMemory),
            ("NodePercent_ShouldCountTheStoppedLaboVms", NodePercent_ShouldCountTheStoppedLaboVms),
            ("Status_WhenNotReady_ShouldFollowTheState (LaboState.Creating, LaboFleetStatus.Busy)", () => Status_WhenNotReady_ShouldFollowTheState(LaboState.Creating, LaboFleetStatus.Busy)),
            ("Status_WhenNotReady_ShouldFollowTheState (LaboState.Deleting, LaboFleetStatus.Busy)", () => Status_WhenNotReady_ShouldFollowTheState(LaboState.Deleting, LaboFleetStatus.Busy)),
            ("Status_WhenNotReady_ShouldFollowTheState (LaboState.Failed, LaboFleetStatus.Failed)", () => Status_WhenNotReady_ShouldFollowTheState(LaboState.Failed, LaboFleetStatus.Failed)),
            ("Status_WhenNotReady_ShouldFollowTheState (LaboState.Expired, LaboFleetStatus.Expired)", () => Status_WhenNotReady_ShouldFollowTheState(LaboState.Expired, LaboFleetStatus.Expired)),
            ("""Status_WhenReady_ShouldCountTheRunningVms (new[] { "running", "running" }, LaboFleetStatus.Running)""", () => Status_WhenReady_ShouldCountTheRunningVms(new[] { "running", "running" }, LaboFleetStatus.Running)),
            ("""Status_WhenReady_ShouldCountTheRunningVms (new[] { "running", "stopped" }, LaboFleetStatus.Partial)""", () => Status_WhenReady_ShouldCountTheRunningVms(new[] { "running", "stopped" }, LaboFleetStatus.Partial)),
            ("""Status_WhenReady_ShouldCountTheRunningVms (new[] { "stopped", "stopped" }, LaboFleetStatus.Stopped)""", () => Status_WhenReady_ShouldCountTheRunningVms(new[] { "stopped", "stopped" }, LaboFleetStatus.Stopped)),
            ("Status_WhenReady_ShouldCountTheRunningVms (new string[0], LaboFleetStatus.Stopped)", () => Status_WhenReady_ShouldCountTheRunningVms(Array.Empty<string>(), LaboFleetStatus.Stopped)),
            ("""Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder (24, "J-24", LaboExpiryLevel.Normal)""", () => Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder(24, "J-24", LaboExpiryLevel.Normal)),
            ("""Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder (4, "J-4", LaboExpiryLevel.Normal)""", () => Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder(4, "J-4", LaboExpiryLevel.Normal)),
            ("""Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder (3, "J-3", LaboExpiryLevel.Soon)""", () => Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder(3, "J-3", LaboExpiryLevel.Soon)),
            ("""Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder (2, "J-2", LaboExpiryLevel.Soon)""", () => Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder(2, "J-2", LaboExpiryLevel.Soon)),
            ("Expiry_WhenTheDateIsPastButTheSchedulerHasNotRunYet_ShouldSayExpired", Expiry_WhenTheDateIsPastButTheSchedulerHasNotRunYet_ShouldSayExpired),
            ("""VmMark_ShouldFollowTheEnvironmentThenTheVm (LaboState.Creating, "stopped", LaboVmMark.Pending)""", () => VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState.Creating, "stopped", LaboVmMark.Pending)),
            ("""VmMark_ShouldFollowTheEnvironmentThenTheVm (LaboState.Failed, "running", LaboVmMark.Failed)""", () => VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState.Failed, "running", LaboVmMark.Failed)),
            ("""VmMark_ShouldFollowTheEnvironmentThenTheVm (LaboState.Ready, "running", LaboVmMark.Running)""", () => VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState.Ready, "running", LaboVmMark.Running)),
            ("""VmMark_ShouldFollowTheEnvironmentThenTheVm (LaboState.Expired, "stopped", LaboVmMark.Stopped)""", () => VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState.Expired, "stopped", LaboVmMark.Stopped)),
            ("""VmMark_ShouldFollowTheEnvironmentThenTheVm (LaboState.Ready, "absente", LaboVmMark.Missing)""", () => VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState.Ready, "absente", LaboVmMark.Missing)),
            ("""CapLevel_ShouldWarnNearTheCapAndAlertAbove (50, 85, "usage-ok")""", () => CapLevel_ShouldWarnNearTheCapAndAlertAbove(50, 85, "usage-ok")),
            ("""CapLevel_ShouldWarnNearTheCapAndAlertAbove (75, 85, "usage-warning")""", () => CapLevel_ShouldWarnNearTheCapAndAlertAbove(75, 85, "usage-warning")),
            ("""CapLevel_ShouldWarnNearTheCapAndAlertAbove (90, 85, "usage-critical")""", () => CapLevel_ShouldWarnNearTheCapAndAlertAbove(90, 85, "usage-critical")),
            ("""CapLevel_ShouldFollowTheGaugeSetting (65, 85, 70, "usage-warning")""", () => CapLevel_ShouldFollowTheGaugeSetting(65, 85, 70, "usage-warning")),
            ("""CapLevel_ShouldFollowTheGaugeSetting (65, 85, 85, "usage-ok")""", () => CapLevel_ShouldFollowTheGaugeSetting(65, 85, 85, "usage-ok")),
            ("""CapLevel_ShouldFollowTheGaugeSetting (80, 100, 85, "usage-ok")""", () => CapLevel_ShouldFollowTheGaugeSetting(80, 100, 85, "usage-ok")),
            ("""CapLevel_ShouldFollowTheGaugeSetting (80, 100, 75, "usage-warning")""", () => CapLevel_ShouldFollowTheGaugeSetting(80, 100, 75, "usage-warning")),
            ("""CapLevel_ShouldFollowTheGaugeSetting (101, 100, 75, "usage-critical")""", () => CapLevel_ShouldFollowTheGaugeSetting(101, 100, 75, "usage-critical")),
            ("NodePercent_WhenTotalIsUnknown_ShouldBeZero", NodePercent_WhenTotalIsUnknown_ShouldBeZero));

        void Filter_WhenSearching_ShouldLookInNameOwnerModelAndVlanIgnoringCaseAndAccents()
        {
            var fautes = new List<string>();
            foreach (var (search, expected) in Filter_WhenSearching_ShouldLookInNameOwnerModelAndVlanIgnoringCaseAndAccentsCases)
            {
                try { Check(search, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({search}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string search, string expected)
            {
                var envs = new[]
                {
                    Env("compil", vlan: 107, model: "Compilation"), Env("recette", ownerName: "Sophie Laurent", model: "Modèle Entra ID", vlan: 103) with { Note = "SSO client : Ticket 4521" }
                };

                Assert.That(string.Join(",", LaboFleet.Filter(envs, null, null, search).Select(e => e.Name)), Is.EqualTo(expected));
            }
        }

        void Filter_WhenStatusOwnerAndSearchAreSet_ShouldKeepTheMatchingOnes()
        {
            var envs = new[]
            {
                Env("compil"), Env("recette-boreal", owner: "sophie", ownerName: "Sophie Laurent"), Env("test-upgrade", LaboState.Expired, owner: "marc")
            };

            Assert.That(LaboFleet.Filter(envs, LaboFleetStatus.Running, null, null).Select(e => e.Name), Is.EqualTo(new[] { "compil", "recette-boreal" }));
            Assert.That(LaboFleet.Filter(envs, null, new HashSet<string> { "sophie" }, null).Select(e => e.Name), Is.EqualTo(new[] { "recette-boreal" }));
            Assert.That(LaboFleet.Filter(envs, LaboFleetStatus.Running, new HashSet<string> { "marc" }, null), Is.Empty);
            Assert.That(LaboFleet.Filter(envs, null, new HashSet<string> { "sophie", "marc" }, null).Select(e => e.Name), Is.EqualTo(new[] { "recette-boreal", "test-upgrade" }));
            Assert.That(LaboFleet.Filter(envs, null, new HashSet<string>(), null), Has.Count.EqualTo(3));
        }

        void Attention_ShouldPutFailedThenExpiredFirstThenTheNearestExpiry()
        {
            var envs = new[]
            {
                Env("later", expiresInDays: 20), Env("soon", expiresInDays: 2), Env("expired", LaboState.Expired, expiresInDays: -2),
                Env("failed", LaboState.Failed, expiresInDays: 24)
            };

            Assert.That(envs.OrderBy(LaboFleet.Attention).Select(e => e.Name), Is.EqualTo(new[] { "failed", "expired", "soon", "later" }));
        }

        void Counts_ShouldGiveEveryStatusEvenEmpty()
        {
            var counts = LaboFleet.Counts([Env("a"), Env("b"), Env("c", LaboState.Expired)]);

            Assert.That(counts[LaboFleetStatus.Running], Is.EqualTo(2));
            Assert.That(counts[LaboFleetStatus.Expired], Is.EqualTo(1));
            Assert.That(counts[LaboFleetStatus.Failed], Is.Zero);
            Assert.That(counts.Keys, Is.EquivalentTo(LaboFleet.Statuses));
        }

        void Owners_ShouldBeDistinctAndSortedByName()
        {
            var owners = LaboFleet.Owners([Env("a", owner: "z", ownerName: "Zoé"), Env("b", owner: "j", ownerName: "Julie"), Env("c", owner: "z", ownerName: "Zoé")]);

            Assert.That(owners, Is.EqualTo(new[] { new LaboFleetOwner("j", "Julie"), new LaboFleetOwner("z", "Zoé") }));
        }

        void Expiry_WhenExpired_ShouldSayExpired()
        {
            var badge = LaboFleet.Expiry(_Now, Env("e", LaboState.Expired, expiresInDays: -3), 3);

            Assert.That(badge, Is.EqualTo(new LaboExpiryBadge("expiré", LaboExpiryLevel.Expired)));
        }

        void Totals_ShouldSumEnvironmentsVmsAndMemory() =>
            Assert.That(LaboFleet.Totals([Env("a", vms: ["running", "stopped"], memoryMb: 10240), Env("b", memoryMb: 6144)]),
                Is.EqualTo(new LaboFleetTotals(2, 3, 16384)));

        void NodePercent_ShouldCountTheStoppedLaboVms() =>
            Assert.That(LaboFleet.NodePercent(new LaboCapacityNodeDto { Name = "n", Online = true, MemUsedMb = 40, LaboStoppedMb = 10, MemTotalMb = 100 }),
                Is.EqualTo(50));

        void Status_WhenNotReady_ShouldFollowTheState(LaboState state, LaboFleetStatus expected) =>
            Assert.That(LaboFleet.Status(Env("e", state, ["running"])), Is.EqualTo(expected));

        void Status_WhenReady_ShouldCountTheRunningVms(string[] vms, LaboFleetStatus expected) =>
            Assert.That(LaboFleet.Status(Env("e", vms: vms)), Is.EqualTo(expected));

        void Expiry_WhenNotExpired_ShouldGiveTheDaysLeftAndWarnWithinTheReminder(int days, string text, LaboExpiryLevel level) =>
            Assert.That(LaboFleet.Expiry(_Now, Env("e", expiresInDays: days), 3), Is.EqualTo(new LaboExpiryBadge(text, level)));

        void Expiry_WhenTheDateIsPastButTheSchedulerHasNotRunYet_ShouldSayExpired() =>
            Assert.That(LaboFleet.Expiry(_Now, Env("e", expiresInDays: -1), 3).Level, Is.EqualTo(LaboExpiryLevel.Expired));

        void VmMark_ShouldFollowTheEnvironmentThenTheVm(LaboState state, string status, LaboVmMark expected) =>
            Assert.That(LaboFleet.VmMark(state, status), Is.EqualTo(expected));

        void CapLevel_ShouldWarnNearTheCapAndAlertAbove(double percent, double cap, string expected) =>
            Assert.That(LaboFleet.CapLevel(percent, cap), Is.EqualTo(expected));

        // <summary>Orange at 85% of the cap becomes the "Lab gauges in orange" setting.</summary>
        void CapLevel_ShouldFollowTheGaugeSetting(double percent, double cap, long warning, string expected) =>
            Assert.That(LaboFleet.CapLevel(percent, cap, warning), Is.EqualTo(expected));

        void NodePercent_WhenTotalIsUnknown_ShouldBeZero() =>
            Assert.That(LaboFleet.NodePercent(new LaboCapacityNodeDto { Name = "n" }), Is.Zero);
    }

    private static readonly (string search, string expected)[] Filter_WhenSearching_ShouldLookInNameOwnerModelAndVlanIgnoringCaseAndAccentsCases =
    [
        ("COMPIL", "compil"),
        ("laurent", "recette"),
        ("modele", "recette"),
        ("107", "compil"),
        ("  ", "compil,recette"),
        ("ticket 4521", "recette"),
    ];
}
