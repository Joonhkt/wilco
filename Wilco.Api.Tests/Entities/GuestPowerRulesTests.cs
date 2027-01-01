using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestPowerRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ForceStopStillUseful_WhenSomethingFollowedOnTheVm_ShouldDropTheButton", ForceStopStillUseful_WhenSomethingFollowedOnTheVm_ShouldDropTheButton),
            ("StartsInOneClick_WhenTestDatacenter_ShouldOnlyConcernStart", StartsInOneClick_WhenTestDatacenter_ShouldOnlyConcernStart),
            ("Allowed_WhenQemuRunning_ShouldIncludeResetButNotStart", Allowed_WhenQemuRunning_ShouldIncludeResetButNotStart),
            ("IsDestructive_ShouldFlagStopAndReset", IsDestructive_ShouldFlagStopAndReset),
            ("Allowed_WhenStopped_ShouldOnlyStart", Allowed_WhenStopped_ShouldOnlyStart),
            ("Allowed_WhenLxcRunning_ShouldNotOfferReset", Allowed_WhenLxcRunning_ShouldNotOfferReset),
            ("Allowed_WhenQmpPaused_ShouldOfferResumeAndStop", Allowed_WhenQmpPaused_ShouldOfferResumeAndStop),
            ("Allowed_WhenTemplate_ShouldOfferNothing", Allowed_WhenTemplate_ShouldOfferNothing),
            ("""IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown ("qmshutdown", true)""", () => IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown("qmshutdown", true)),
            ("""IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown ("vzshutdown", true)""", () => IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown("vzshutdown", true)),
            ("""IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown ("qmstop", false)""", () => IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown("qmstop", false)),
            ("IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown (null, false)", () => IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown(null, false)));

        void ForceStopStillUseful_WhenSomethingFollowedOnTheVm_ShouldDropTheButton()
        {
            var at = new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero);
            TaskDto Task(string upid, string type, int minutes, TaskState state = TaskState.Ok) => new()
            {
                Upid = upid, DatacenterId = "dc", DatacenterName = "DC", Node = "pve1", Type = type, TargetId = "104", StartedAt = at.AddMinutes(minutes), State = state
            };
            var shutdown = Task("u1", "qmshutdown", 0, TaskState.Error);

            Assert.Multiple(() =>
            {
                Assert.That(GuestPowerRules.ForceStopStillUseful(shutdown, [shutdown]), Is.True);
                Assert.That(GuestPowerRules.ForceStopStillUseful(shutdown, [shutdown, Task("u2", "qmstop", 1), Task("u3", "qmstart", 2)]), Is.False,
                    "arrêtée puis redémarrée : un clic forcerait une VM en marche");
                Assert.That(GuestPowerRules.ForceStopStillUseful(shutdown, [shutdown, Task("u0", "qmstart", -5)]), Is.True, "tâche d'avant");
                Assert.That(GuestPowerRules.ForceStopStillUseful(shutdown with { State = TaskState.Ok }, []), Is.False);
                Assert.That(GuestPowerRules.InterruptedByForceStop(shutdown with { EndedAt = at.AddSeconds(10) }, [Task("u2", "qmstop", 0)]), Is.True, "forcé pendant l'attente");
                Assert.That(GuestPowerRules.InterruptedByForceStop(shutdown with { EndedAt = at.AddSeconds(10) }, [Task("u2", "qmstop", 5)]), Is.False, "forcé après");
            });
        }

        void StartsInOneClick_WhenTestDatacenter_ShouldOnlyConcernStart() =>
            Assert.Multiple(() =>
            {
                Assert.That(GuestPowerRules.StartsInOneClick(PowerAction.Start, DatacenterProtection.Test), Is.True);
                Assert.That(GuestPowerRules.StartsInOneClick(PowerAction.Start, DatacenterProtection.Test, fromAddress: true), Is.False, "un lien suivi demande toujours");
                Assert.That(GuestPowerRules.StartsInOneClick(PowerAction.Shutdown, DatacenterProtection.Test), Is.False);
                Assert.That(GuestPowerRules.StartsInOneClick(PowerAction.Start, DatacenterProtection.Production), Is.False);
                Assert.That(GuestPowerRules.OnbootInOneClick(DatacenterProtection.Test), Is.True);
                Assert.That(GuestPowerRules.OnbootInOneClick(DatacenterProtection.Production), Is.False);
            });

        void Allowed_WhenQemuRunning_ShouldIncludeResetButNotStart()
        {
            var actions = GuestPowerRules.Allowed(GuestType.Qemu, "running", "running");
            Assert.Multiple(() =>
            {
                Assert.That(actions, Does.Contain(PowerAction.Reset));
                Assert.That(actions, Does.Contain(PowerAction.Shutdown));
                Assert.That(actions, Does.Not.Contain(PowerAction.Start));
            });
        }

        void IsDestructive_ShouldFlagStopAndReset()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestPowerRules.IsDestructive(PowerAction.Stop), Is.True);
                Assert.That(GuestPowerRules.IsDestructive(PowerAction.Reset), Is.True);
                Assert.That(GuestPowerRules.IsDestructive(PowerAction.Shutdown), Is.False);
            });
        }

        void Allowed_WhenStopped_ShouldOnlyStart() =>
            Assert.That(GuestPowerRules.Allowed(GuestType.Qemu, "stopped"), Is.EqualTo(new[] { PowerAction.Start }));

        void Allowed_WhenLxcRunning_ShouldNotOfferReset() =>
            Assert.That(GuestPowerRules.Allowed(GuestType.Lxc, "running"), Does.Not.Contain(PowerAction.Reset));

        void Allowed_WhenQmpPaused_ShouldOfferResumeAndStop() =>
            Assert.That(GuestPowerRules.Allowed(GuestType.Qemu, "running", "paused"), Is.EquivalentTo(new[] { PowerAction.Resume, PowerAction.Stop }));

        void Allowed_WhenTemplate_ShouldOfferNothing() =>
            Assert.That(GuestPowerRules.Allowed(GuestType.Qemu, "stopped", isTemplate: true), Is.Empty);

        // ------------------------------------------------------------------ stop failure, test VM in one click
        void IsShutdownTask_WhenGivenATaskType_ShouldOnlyMatchTheCleanShutdown(string? type, bool expected) =>
            Assert.That(GuestPowerRules.IsShutdownTask(type), Is.EqualTo(expected));
    }
}
