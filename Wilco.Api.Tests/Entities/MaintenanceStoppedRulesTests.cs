using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Stopped VMs and containers of an evacuated node: migrate (default) or leave on the node.</summary>
[TestFixture]
public sealed class MaintenanceStoppedRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Stays_WhenGlobalChoiceThenOneLineChanged_ShouldFollowTheLine", Stays_WhenGlobalChoiceThenOneLineChanged_ShouldFollowTheLine),
            ("IsValid_WhenListIsNullTooLongOrHasBadNumbers_ShouldRefuse", IsValid_WhenListIsNullTooLongOrHasBadNumbers_ShouldRefuse),
            ("Summary_WhenAllSameOrNone_ShouldGiveTheGlobalChoice", Summary_WhenAllSameOrNone_ShouldGiveTheGlobalChoice),
            ("Stays_WhenNothingChosen_ShouldMigrateByDefault", Stays_WhenNothingChosen_ShouldMigrateByDefault),
            ("Request_WhenStoppedStayListHasBadNumber_ShouldBeRefused", Request_WhenStoppedStayListHasBadNumber_ShouldBeRefused),
            ("Stays_WhenStoppedVmIsListed_ShouldStayOnTheNode", Stays_WhenStoppedVmIsListed_ShouldStayOnTheNode),
            ("Stays_WhenVmIsRunning_ShouldNeverBeLeftByThisChoice", Stays_WhenVmIsRunning_ShouldNeverBeLeftByThisChoice),
            ("Apply_WhenAllLeft_ShouldNameEveryStoppedVmOnce", Apply_WhenAllLeft_ShouldNameEveryStoppedVmOnce),
            ("Apply_WhenAllMigrated_ShouldNameNone", Apply_WhenAllMigrated_ShouldNameNone),
            ("Line_WhenGuestsLeft_ShouldNameTheNodeAndTheGuests", Line_WhenGuestsLeft_ShouldNameTheNodeAndTheGuests),
            ("ToMove_WhenResumedAfterLeavingStoppedVmsAndShuttingSomeDown_ShouldCountNone", ToMove_WhenResumedAfterLeavingStoppedVmsAndShuttingSomeDown_ShouldCountNone));

        void ToMove_WhenResumedAfterLeavingStoppedVmsAndShuttingSomeDown_ShouldCountNone()
        {
            // "No, leave them" (101, 102), then 103 and 104 shut down by the maintenance, then "Resume".
            (int, bool, bool)[] guests = [(101, false, true), (102, false, true), (103, false, true), (104, false, true), (105, true, true), (106, false, true)];
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStoppedRules.ToMove(guests.Take(5), [101, 102], [103, 104]), Is.Zero, "laissées et éteintes par elle : rien à déplacer");
                Assert.That(MaintenanceStoppedRules.ToMove(guests, [101, 102], [103, 104]), Is.EqualTo(1), "106 arrêtée, ni laissée ni éteinte par elle : part");
                Assert.That(MaintenanceStoppedRules.ToMove(guests, [], []), Is.EqualTo(5), "sans choix : toutes les arrêtées partent");
            });
        }

        void Stays_WhenGlobalChoiceThenOneLineChanged_ShouldFollowTheLine()
        {
            // "Leave them all", then VM 102 set back to "Migrate": only that one leaves.
            var stay = MaintenanceStoppedRules.Apply(StoppedGuestsChoice.Stay, [101, 102, 103]).Where(id => id != 102).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStoppedRules.Stays(false, 101, stay), Is.True);
                Assert.That(MaintenanceStoppedRules.Stays(false, 102, stay), Is.False);
                Assert.That(MaintenanceStoppedRules.Summary([101, 102, 103], stay), Is.Null, "mélange : pas de choix global affiché");
            });
        }

        void IsValid_WhenListIsNullTooLongOrHasBadNumbers_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStoppedRules.IsValid([101], 5), Is.True);
                Assert.That(MaintenanceStoppedRules.IsValid(null, 5), Is.False);
                Assert.That(MaintenanceStoppedRules.IsValid([0], 5), Is.False);
                Assert.That(MaintenanceStoppedRules.IsValid([1, 2, 3], 2), Is.False);
            });
        }

        void Summary_WhenAllSameOrNone_ShouldGiveTheGlobalChoice()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStoppedRules.Summary([1, 2], []), Is.EqualTo(StoppedGuestsChoice.Migrate));
                Assert.That(MaintenanceStoppedRules.Summary([1, 2], [1, 2]), Is.EqualTo(StoppedGuestsChoice.Stay));
                Assert.That(MaintenanceStoppedRules.Summary([], []), Is.Null);
            });
        }

        void Stays_WhenNothingChosen_ShouldMigrateByDefault()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceStoppedRules.Stays(running: false, 101, null), Is.False);
                Assert.That(MaintenanceStoppedRules.Stays(running: false, 101, []), Is.False);
            });
        }

        void Request_WhenStoppedStayListHasBadNumber_ShouldBeRefused()
        {
            var request = new MaintenanceRequest { StoppedStayVmIds = [-3] };

            Assert.That(MaintenanceValidator.Request(request, 4), Is.EqualTo(Messages.Maintenance_Validation_Unknown));
        }

        void Stays_WhenStoppedVmIsListed_ShouldStayOnTheNode()
        {
            Assert.That(MaintenanceStoppedRules.Stays(running: false, 101, [101, 102]), Is.True);
        }

        void Stays_WhenVmIsRunning_ShouldNeverBeLeftByThisChoice()
        {
            Assert.That(MaintenanceStoppedRules.Stays(running: true, 101, [101]), Is.False);
        }

        void Apply_WhenAllLeft_ShouldNameEveryStoppedVmOnce()
        {
            Assert.That(MaintenanceStoppedRules.Apply(StoppedGuestsChoice.Stay, [103, 101, 103, 102]), Is.EqualTo(new[] { 101, 102, 103 }));
        }

        void Apply_WhenAllMigrated_ShouldNameNone()
        {
            Assert.That(MaintenanceStoppedRules.Apply(StoppedGuestsChoice.Migrate, [101, 102]), Is.Empty);
        }

        void Line_WhenGuestsLeft_ShouldNameTheNodeAndTheGuests()
        {
            Assert.That(MaintenanceStoppedRules.Line("pve-node-19", ["a (101)", "b (102)"]), Does.Contain("pve-node-19").And.Contain("(éteintes)").And.Contain(":\na (101)\nb (102)"));
        }
    }
}
