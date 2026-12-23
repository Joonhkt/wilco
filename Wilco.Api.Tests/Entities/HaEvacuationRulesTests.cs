using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class HaEvacuationRulesTests
{
    private static GuestSummary Guest(int vmId, string node, string? haState = null, string status = "running") => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = $"vm-{vmId}", Node = node, Status = status, HaState = haState
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Needed_WhenTheNodeWasEmptiedOfItsHaGuests_ShouldStillAskForTheHaMaintenance", Needed_WhenTheNodeWasEmptiedOfItsHaGuests_ShouldStillAskForTheHaMaintenance),
            ("SplitLeft_WhenTheHaMaintenanceFollows_ShouldLeaveTheHaGuestsToIt", SplitLeft_WhenTheHaMaintenanceFollows_ShouldLeaveTheHaGuestsToIt),
            ("SplitLeft_WhenNoHaMaintenanceFollows_ShouldCountEveryGuest", SplitLeft_WhenNoHaMaintenanceFollows_ShouldCountEveryGuest),
            ("Needed_WhenAnHaGuestIsStillOnTheNode_ShouldAskForTheHaMaintenance", Needed_WhenAnHaGuestIsStillOnTheNode_ShouldAskForTheHaMaintenance));

        void Needed_WhenTheNodeWasEmptiedOfItsHaGuests_ShouldStillAskForTheHaMaintenance()
        {
            GuestSummary[] guests = [Guest(105, "pve-node-02", "started"), Guest(106, "pve-node-02")];

            Assert.Multiple(() =>
            {
                Assert.That(HaEvacuationRules.Needed(guests, "pve-node-01", new HashSet<int> { 105 }), Is.True, "105 sous HA, évacuée de pve-node-01");
                Assert.That(HaEvacuationRules.Needed(guests, "pve-node-01", new HashSet<int> { 106 }), Is.False, "106 évacuée, hors HA");
                Assert.That(HaEvacuationRules.Needed(guests, "pve-node-01", new HashSet<int>()), Is.False, "rien parti de pve-node-01");
            });
        }

        void SplitLeft_WhenTheHaMaintenanceFollows_ShouldLeaveTheHaGuestsToIt()
        {
            GuestSummary[] left = [Guest(105, "pve-node-01", "started"), Guest(106, "pve-node-01"), Guest(107, "pve-node-01", "error")];

            var (blocking, forHa) = HaEvacuationRules.SplitLeft(left, haFollows: true);

            Assert.Multiple(() =>
            {
                Assert.That(forHa.Select(g => g.VmId), Is.EqualTo(new[] { 105 }), "ramenée par la HA : la maintenance HA la déplacera");
                Assert.That(blocking.Select(g => g.VmId), Is.EqualTo(new[] { 106, 107 }), "hors HA ou en erreur : la HA ne la déplace pas");
            });
        }

        void SplitLeft_WhenNoHaMaintenanceFollows_ShouldCountEveryGuest()
        {
            var (blocking, forHa) = HaEvacuationRules.SplitLeft([Guest(105, "pve-node-01", "started")], haFollows: false);

            Assert.Multiple(() =>
            {
                Assert.That(blocking, Has.Count.EqualTo(1));
                Assert.That(forHa, Is.Empty);
            });
        }

        void Needed_WhenAnHaGuestIsStillOnTheNode_ShouldAskForTheHaMaintenance()
        {
            Assert.That(HaEvacuationRules.Needed([Guest(105, "pve-node-01", "stopped", "stopped")], "pve-node-01", new HashSet<int>()), Is.True);
        }
    }
}
