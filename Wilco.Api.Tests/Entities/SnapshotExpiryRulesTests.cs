using Entities.Resources;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Automatic deletion of the pre-update snapshot: delay, planned time and "0 min" decision (pure core).</summary>
[TestFixture]
public sealed class SnapshotExpiryRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenAChoice_ShouldRefuseOnlyABadCustomDelay", Validate_WhenAChoice_ShouldRefuseOnlyABadCustomDelay),
            ("Decide_WhenACheckFails_ShouldKeepTheSnapshotWithTheFirstReason", Decide_WhenACheckFails_ShouldKeepTheSnapshotWithTheFirstReason),
            ("FromSetting_WhenAValue_ShouldGiveTheChoiceOrManual", FromSetting_WhenAValue_ShouldGiveTheChoiceOrManual),
            ("DueAt_WhenTimed_ShouldBeTheSnapshotTimePlusTheDelay", DueAt_WhenTimed_ShouldBeTheSnapshotTimePlusTheDelay),
            ("WithDeleteAt_WhenPlanned_ShouldGiveTheEarliestDueToThatSnapshotOnly", () =>
            {
                var due = new DateTimeOffset(2026, 11, 7, 8, 0, 0, TimeSpan.Zero);
                var list = SnapshotExpiryRules.WithDeleteAt([new SnapshotDto { Name = "f05a-s1" }, new SnapshotDto { Name = "garde" }],
                    [("f05a-s1", due.AddHours(2)), ("f05a-s1", due), ("autre", due)]);
                Assert.That(list.Select(s => s.DeleteAt), Is.EqualTo(new DateTimeOffset?[] { due, null }));
            }),
            ("WithDeleteAt_WhenThePackageTextSaysByHand_ShouldNotContradictThePlan", () =>
            {
                var due = new DateTimeOffset(2026, 11, 8, 15, 44, 6, TimeSpan.Zero);
                var list = SnapshotExpiryRules.WithDeleteAt(
                    [new SnapshotDto { Name = "a", Description = Messages.Packages_SnapshotDescriptionLxc }, new SnapshotDto { Name = "b", Description = "mon texte" }, new SnapshotDto { Name = "c", Description = Messages.Packages_SnapshotDescription }],
                    [("a", due), ("b", due)]);
                Assert.That(list.Select(s => s.Description), Is.EqualTo(new[] { Messages.Packages_SnapshotDescriptionPlanned, "mon texte", Messages.Packages_SnapshotDescription }));
                Assert.That(Messages.Packages_SnapshotDescriptionPlanned, Does.Not.Contain("à la main"));
            }),
            ("AutoCheckStepLabel_WhenAContainer_ShouldNotPromiseAnAgentCheckOrADeletion", () =>
            {
                Assert.That(SnapshotExpiryRules.AutoCheckStepLabel(true, "vm-1"), Does.Contain("agent QEMU").And.Contain("suppression du snapshot"));
                var lxc = SnapshotExpiryRules.AutoCheckStepLabel(false, "ct-1");
                Assert.That(lxc, Does.Contain("ct-1").And.Contain("Garder").And.Not.Contain("suppression"));
            }),
            ("AuditActionOf_WhenOnlyPlannedCancelledOrKept_ShouldNotSaySnapshotDeleted", () =>
                Assert.That((SnapshotExpiryRules.AuditActionOf(true), SnapshotExpiryRules.AuditActionOf(false)), Is.EqualTo((AuditActions.SnapshotDelete, AuditActions.Update)))),
            ("AuditTitle_WhenKeptCancelledPlannedOrDeleted_ShouldSayWhatHappenedWithTheSnapshotName", AuditTitle_WhenKeptCancelledPlannedOrDeleted_ShouldSayWhatHappenedWithTheSnapshotName),
            ("Delay_WhenManualOrNowOrAnInvalidCustom_ShouldNotBeATimer", Delay_WhenManualOrNowOrAnInvalidCustom_ShouldNotBeATimer),
            ("ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned (SnapshotAutoDelete.Manual, null, true)", () => ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete.Manual, null, true)),
            ("ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned (SnapshotAutoDelete.Day, null, true)", () => ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete.Day, null, true)),
            ("ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned (SnapshotAutoDelete.Week, null, true)", () => ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete.Week, null, true)),
            ("ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned (SnapshotAutoDelete.Now, null, false)", () => ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete.Now, null, false)),
            ("ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned (SnapshotAutoDelete.Custom, 0, false)", () => ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete.Custom, 0, false)),
            ("Delay_WhenATimedChoice_ShouldGiveItsHours (SnapshotAutoDelete.Hour, null, 1)", () => Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete.Hour, null, 1)),
            ("Delay_WhenATimedChoice_ShouldGiveItsHours (SnapshotAutoDelete.Day, null, 24)", () => Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete.Day, null, 24)),
            ("Delay_WhenATimedChoice_ShouldGiveItsHours (SnapshotAutoDelete.Week, null, 168)", () => Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete.Week, null, 168)),
            ("Delay_WhenATimedChoice_ShouldGiveItsHours (SnapshotAutoDelete.Custom, 36, 36)", () => Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete.Custom, 36, 36)),
            ("Delay_WhenATimedChoice_ShouldGiveItsHours (SnapshotAutoDelete.Custom, 2160, 2160)", () => Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete.Custom, 2160, 2160)),
            ("RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere (TaskState.Ok, false)", () => RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere(TaskState.Ok, false)),
            ("RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere (TaskState.Warning, false)", () => RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere(TaskState.Warning, false)),
            ("RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere (TaskState.Error, true)", () => RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere(TaskState.Error, true)),
            ("RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere (TaskState.Running, true)", () => RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere(TaskState.Running, true)),
            ("Decide_WhenEverythingIsFine_ShouldAllowTheDeletion", Decide_WhenEverythingIsFine_ShouldAllowTheDeletion),
            ("KeptText_WhenAReason_ShouldBeSaid", KeptText_WhenAReason_ShouldBeSaid),
            ("Defaults_WhenANewDatabase_ShouldBeManual", Defaults_WhenANewDatabase_ShouldBeManual));

        void Validate_WhenAChoice_ShouldRefuseOnlyABadCustomDelay()
        {
            (SnapshotAutoDelete mode, int? hours, bool refused)[] table =
            [
                (SnapshotAutoDelete.Custom, null, true),
                (SnapshotAutoDelete.Custom, 0, true),
                (SnapshotAutoDelete.Custom, -3, true),
                (SnapshotAutoDelete.Custom, 2161, true),
                (SnapshotAutoDelete.Custom, 1, false),
                (SnapshotAutoDelete.Manual, null, false),
                (SnapshotAutoDelete.Now, null, false),
                ((SnapshotAutoDelete)99, null, true),
            ];
            var fautes = new List<string>();
            foreach (var (mode, hours, refused) in table)
                try { Validate_WhenAChoice_ShouldRefuseOnlyABadCustomDelayCas(mode, hours, refused); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({mode}, {hours}, {refused}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        // <summary>The first failing check gives the reason, in order: update, pending reboot, container, ping, command.</summary>
        void Decide_WhenACheckFails_ShouldKeepTheSnapshotWithTheFirstReason()
        {
            (bool qemu, bool updated, bool reboot, bool? ping, bool? exec, SnapshotKeepReason expected)[] table =
            [
                (true, false, false, true, true, SnapshotKeepReason.UpdateFailed),
                (true, true, true, true, true, SnapshotKeepReason.RebootPending),
                (false, true, false, null, null, SnapshotKeepReason.NoAgent),
                (true, true, false, false, null, SnapshotKeepReason.AgentSilent),
                (true, true, false, null, null, SnapshotKeepReason.AgentSilent),
                (true, true, false, true, false, SnapshotKeepReason.ExecFailed),
                (true, true, false, true, null, SnapshotKeepReason.ExecFailed),
            ];
            var fautes = new List<string>();
            foreach (var (qemu, updated, reboot, ping, exec, expected) in table)
                try { Decide_WhenACheckFails_ShouldKeepTheSnapshotWithTheFirstReasonCas(qemu, updated, reboot, ping, exec, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({qemu}, {updated}, {reboot}, {ping}, {exec}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void FromSetting_WhenAValue_ShouldGiveTheChoiceOrManual()
        {
            (string? value, SnapshotAutoDelete expected)[] table =
            [
                (PaquetsSettings.AutoManual, SnapshotAutoDelete.Manual),
                (PaquetsSettings.AutoNow, SnapshotAutoDelete.Now),
                (PaquetsSettings.AutoHour, SnapshotAutoDelete.Hour),
                (PaquetsSettings.AutoDay, SnapshotAutoDelete.Day),
                (PaquetsSettings.AutoWeek, SnapshotAutoDelete.Week),
                ("n'importe quoi", SnapshotAutoDelete.Manual),
                (null, SnapshotAutoDelete.Manual),
            ];
            var fautes = new List<string>();
            foreach (var (value, expected) in table)
                try { FromSetting_WhenAValue_ShouldGiveTheChoiceOrManualCas(value, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({value}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DueAt_WhenTimed_ShouldBeTheSnapshotTimePlusTheDelay()
        {
            var taken = new DateTimeOffset(2026, 10, 24, 18, 30, 0, TimeSpan.Zero);
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotExpiryRules.DueAt(taken, SnapshotAutoDelete.Hour, null), Is.EqualTo(taken.AddHours(1)));
                Assert.That(SnapshotExpiryRules.DueAt(taken, SnapshotAutoDelete.Week, null), Is.EqualTo(taken.AddDays(7)));
                Assert.That(SnapshotExpiryRules.DueAt(taken, SnapshotAutoDelete.Custom, 5), Is.EqualTo(taken.AddHours(5)));
                Assert.That(SnapshotExpiryRules.DueAt(taken, SnapshotAutoDelete.Now, null), Is.Null, "« 0 min » : décidé à la fin de la mise à jour");
                Assert.That(SnapshotExpiryRules.DueAt(taken, SnapshotAutoDelete.Manual, null), Is.Null);
            });
        }

        void Delay_WhenManualOrNowOrAnInvalidCustom_ShouldNotBeATimer()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotExpiryRules.Delay(SnapshotAutoDelete.Manual, null), Is.Null);
                Assert.That(SnapshotExpiryRules.Delay(SnapshotAutoDelete.Now, null), Is.EqualTo(TimeSpan.Zero));
                Assert.That(SnapshotExpiryRules.Delay(SnapshotAutoDelete.Custom, null), Is.Null);
                Assert.That(SnapshotExpiryRules.Delay(SnapshotAutoDelete.Custom, 0), Is.Null);
                Assert.That(SnapshotExpiryRules.Delay(SnapshotAutoDelete.Custom, SnapshotExpiryRules.CustomMaxHours + 1), Is.Null);
            });
        }

        void ValidateAtCreation_WhenModeIsChosen_ShouldRefuseOnlyWhatCannotBePlanned(SnapshotAutoDelete mode, int? hours, bool valid) =>
            Assert.That(SnapshotExpiryRules.ValidateAtCreation(mode, hours) is null, Is.EqualTo(valid));

        void Delay_WhenATimedChoice_ShouldGiveItsHours(SnapshotAutoDelete mode, int? hours, int expected) =>
            Assert.That(SnapshotExpiryRules.Delay(mode, hours), Is.EqualTo(TimeSpan.FromHours(expected)));

        void RestoreAfterFailedDelete_WhenTheTaskEnds_ShouldRestoreOnlyIfTheSnapshotIsStillThere(TaskState state, bool restored) =>
            Assert.That(SnapshotExpiryRules.RestoreAfterFailedDelete(state), Is.EqualTo(restored));

        void Decide_WhenEverythingIsFine_ShouldAllowTheDeletion() =>
            Assert.That(SnapshotExpiryRules.Decide(true, true, false, true, true), Is.EqualTo(SnapshotKeepReason.None));

        void KeptText_WhenAReason_ShouldBeSaid() =>
            Assert.That(Enum.GetValues<SnapshotKeepReason>().Where(r => r != SnapshotKeepReason.None).Select(SnapshotExpiryRules.KeptText), Has.All.Not.Empty);

        void Defaults_WhenANewDatabase_ShouldBeManual() =>
            Assert.That(SnapshotExpiryRules.FromSetting(PaquetsSettings.SnapshotAuto.Default), Is.EqualTo(SnapshotAutoDelete.Manual));
    }

    private static void Validate_WhenAChoice_ShouldRefuseOnlyABadCustomDelayCas(SnapshotAutoDelete mode, int? hours, bool refused) =>
        Assert.That(SnapshotExpiryRules.Validate(mode, hours) is not null, Is.EqualTo(refused));

    private static void Decide_WhenACheckFails_ShouldKeepTheSnapshotWithTheFirstReasonCas(bool qemu, bool updated, bool reboot, bool? ping, bool? exec, SnapshotKeepReason expected) =>
        Assert.That(SnapshotExpiryRules.Decide(qemu, updated, reboot, ping, exec), Is.EqualTo(expected));

    private static void FromSetting_WhenAValue_ShouldGiveTheChoiceOrManualCas(string? value, SnapshotAutoDelete expected) =>
        Assert.That(SnapshotExpiryRules.FromSetting(value), Is.EqualTo(expected));

    // A kept (failed update, CT without agent) or cancelled deletion read "Delete the snapshot", without its name.
    private static void AuditTitle_WhenKeptCancelledPlannedOrDeleted_ShouldSayWhatHappenedWithTheSnapshotName()
    {
        static string? Title(string key, params object?[] args) =>
            SnapshotExpiryRules.AuditTitle("Supprimer le snapshot", global::Entities.Localization.AuditDetail.Of(key, args).ToJson());

        Assert.Multiple(() =>
        {
            Assert.That(Title("Packages_Auto_Audit_Kept", "ct-1", 141055, "avant-maj-0811-141200", "pas d'agent QEMU"),
                Is.EqualTo("Snapshot « avant-maj-0811-141200 » gardé : pas d'agent QEMU"));
            Assert.That(Title("Packages_Auto_Audit_Cancelled", "ct-1", 141055, "avant-maj-0811-141200"), Does.StartWith("Suppression automatique du snapshot « avant-maj-0811-141200 » annulée"));
            Assert.That(Title("Packages_Auto_Audit_Planned", "ct-1", 141055, "avant-maj-0811-141200", "08/11 18:30"), Does.StartWith("Snapshot « avant-maj-0811-141200 » à supprimer"));
            Assert.That(Title("Packages_Auto_Audit_Deleted", "vm-1", 101, "avant-maj-0811-141200", "0 min"), Is.EqualTo("Supprimer le snapshot « avant-maj-0811-141200 »"));
            Assert.That(Title("Packages_Audit", "vm-1", 101, "Tout", "s"), Is.Null, "autre entrée : titre de l'action");
            Assert.That(SnapshotExpiryRules.AuditTitle("Supprimer le snapshot", null), Is.Null, "entrée d'avant, sans morceaux");
        });
    }
}
