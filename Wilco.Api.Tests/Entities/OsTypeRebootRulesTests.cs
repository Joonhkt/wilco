using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OsTypeRebootRulesTests
{
    private static GuestSummary Guest(string status, bool template = false) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = 112, Name = "app-01", Node = "pve-node-01", Status = status, IsTemplate = template
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Note_WhenRebootIsChosenOrNot_ShouldTellWhichOne", Note_WhenRebootIsChosenOrNot_ShouldTellWhichOne),
            ("ShouldReboot_WhenTheGuestStoppedSinceThePreview_ShouldNeverStartIt", ShouldReboot_WhenTheGuestStoppedSinceThePreview_ShouldNeverStartIt),
            ("ShouldReboot_WhenTheCorrectionFailed_ShouldNotReboot", ShouldReboot_WhenTheCorrectionFailed_ShouldNotReboot),
            ("ShouldReboot_WhenCorrectedAndStillRunning_ShouldReboot", ShouldReboot_WhenCorrectedAndStillRunning_ShouldReboot),
            ("ShouldReboot_WhenTheGuestIsGone_ShouldNotReboot", ShouldReboot_WhenTheGuestIsGone_ShouldNotReboot),
            ("Reason_WhenRebootIsChosen_ShouldAddItToTheLinuxHintOfARunningGuest", Reason_WhenRebootIsChosen_ShouldAddItToTheLinuxHintOfARunningGuest),
            ("Reason_WhenNoReboot_ShouldSayItAppliesAtTheNextStart", Reason_WhenNoReboot_ShouldSayItAppliesAtTheNextStart),
            ("Reason_WhenTheGuestIsStopped_ShouldOnlyGiveTheHint", Reason_WhenTheGuestIsStopped_ShouldOnlyGiveTheHint),
            ("""Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests (true, "running")""", () => Assert.That(Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests(true, "running"), Is.EqualTo(true))),
            ("""Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests (true, "stopped")""", () => Assert.That(Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests(true, "stopped"), Is.EqualTo(false))),
            ("""Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests (false, "running")""", () => Assert.That(Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests(false, "running"), Is.EqualTo(false))));

        void Note_WhenRebootIsChosenOrNot_ShouldTellWhichOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OsTypeRebootRules.Note(true), Does.StartWith("VM en marche redémarrées"));
                Assert.That(OsTypeRebootRules.Note(false), Does.StartWith("Sans redémarrage"));
            });
        }

        void ShouldReboot_WhenTheGuestStoppedSinceThePreview_ShouldNeverStartIt()
        {
            Assert.That(OsTypeRebootRules.ShouldReboot(true, Guest("stopped")), Is.False);
        }

        void ShouldReboot_WhenTheCorrectionFailed_ShouldNotReboot()
        {
            Assert.That(OsTypeRebootRules.ShouldReboot(false, Guest("running")), Is.False);
        }

        void ShouldReboot_WhenCorrectedAndStillRunning_ShouldReboot()
        {
            Assert.That(OsTypeRebootRules.ShouldReboot(true, Guest("running")), Is.True);
        }

        void ShouldReboot_WhenTheGuestIsGone_ShouldNotReboot()
        {
            Assert.That(OsTypeRebootRules.ShouldReboot(true, null), Is.False);
        }

        void Reason_WhenRebootIsChosen_ShouldAddItToTheLinuxHintOfARunningGuest()
        {
            Assert.That(OsTypeRebootRules.Reason("nom Linux", true, "running"), Is.EqualTo("nom Linux ; en marche : redémarrée après la correction"));
        }

        void Reason_WhenNoReboot_ShouldSayItAppliesAtTheNextStart()
        {
            Assert.That(OsTypeRebootRules.Reason(null, false, "running"), Is.EqualTo("en marche : appliqué au prochain démarrage"));
        }

        void Reason_WhenTheGuestIsStopped_ShouldOnlyGiveTheHint()
        {
            Assert.That(OsTypeRebootRules.Reason("nom Linux", true, "stopped"), Is.EqualTo("nom Linux"));
        }

        bool Planned_WhenRebootIsChosenOrNot_ShouldOnlyPlanRunningGuests(bool reboot, string status) => OsTypeRebootRules.Planned(reboot, status);
    }
}
