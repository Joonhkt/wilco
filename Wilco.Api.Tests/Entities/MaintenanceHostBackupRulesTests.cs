using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Back up the host" before the update: pure verdict (nothing to update, not set up, recent copy, to do),
///     setting turned off, and place of the step in the presets and the plan, just before "Update".
/// </summary>
[TestFixture]
public sealed class MaintenanceHostBackupRulesTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");

    // 05/11/2026 10:00 in Paris (UTC+1).
    private static readonly DateTimeOffset _Now = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _Fresh = TimeSpan.FromHours(24);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Verdict_WhenNothingToUpdate_ShouldNotBeNeededAndSaySo", Verdict_WhenNothingToUpdate_ShouldNotBeNeededAndSaySo),
            ("Verdict_WhenHostBackupIsNotSetUp_ShouldNotBeNeededAndSaySo", Verdict_WhenHostBackupIsNotSetUp_ShouldNotBeNeededAndSaySo),
            ("Verdict_WhenThePbsIsSetButTheNodeCannotBeReached_ShouldSayImpossibleWithTheReason", Verdict_WhenThePbsIsSetButTheNodeCannotBeReached_ShouldSayImpossibleWithTheReason),
            ("Verdict_WhenACopyIsNewerThanTheSetting_ShouldNotBeNeededAndGiveItsTime", Verdict_WhenACopyIsNewerThanTheSetting_ShouldNotBeNeededAndGiveItsTime),
            ("Verdict_WhenTheLastCopyIsOlderThanTheSetting_ShouldBeNeeded", Verdict_WhenTheLastCopyIsOlderThanTheSetting_ShouldBeNeeded),
            ("Verdict_WhenPackagesAreUnreadableAndNoCopy_ShouldBeNeeded", Verdict_WhenPackagesAreUnreadableAndNoCopy_ShouldBeNeeded),
            ("Effective_WhenTheSettingIsOffOrNoUpdate_ShouldRemoveTheStepOnly", Effective_WhenTheSettingIsOffOrNoUpdate_ShouldRemoveTheStepOnly),
            ("Presets_WhenTheyUpdate_ShouldBackUpTheHostAndNeverWithoutUpdate", Presets_WhenTheyUpdate_ShouldBackUpTheHostAndNeverWithoutUpdate),
            ("Plan_WhenTheHostIsBackedUp_ShouldPlaceTheStepJustBeforeTheUpdateWithItsVerdict", Plan_WhenTheHostIsBackedUp_ShouldPlaceTheStepJustBeforeTheUpdateWithItsVerdict),
            ("Normalize_WhenTheUpdateIsUnchecked_ShouldRemoveTheHostBackupSilently", Normalize_WhenTheUpdateIsUnchecked_ShouldRemoveTheHostBackupSilently),
            ("Choices_WhenTheCopyFails_ShouldOfferRetryThenContinueWithoutBackup", Choices_WhenTheCopyFails_ShouldOfferRetryThenContinueWithoutBackup));
    }

    private static void Verdict_WhenNothingToUpdate_ShouldNotBeNeededAndSaySo()
    {
        var verdict = MaintenanceHostBackupRules.Verdict(0, null, "pbs-01", null, _Now, _Fresh, _Paris);

        Assert.That(verdict, Is.EqualTo(new MaintenanceHostBackupDto { Needed = false, Reason = Messages.MaintenanceHostBackup_NothingToUpdate }));
        Assert.That(MaintenanceHostBackupRules.NeedsCard(0), Is.False, "pas de lecture du PBS pour rien");
    }

    private static void Verdict_WhenHostBackupIsNotSetUp_ShouldNotBeNeededAndSaySo()
    {
        var verdict = MaintenanceHostBackupRules.Verdict(12, "Aucun stockage PBS", null, null, _Now, _Fresh, _Paris);

        Assert.That(verdict, Is.EqualTo(new MaintenanceHostBackupDto { Needed = false, Reason = Messages.MaintenanceHostBackup_NotSet }));
    }

    private static void Verdict_WhenThePbsIsSetButTheNodeCannotBeReached_ShouldSayImpossibleWithTheReason()
    {
        var verdict = MaintenanceHostBackupRules.Verdict(12, Messages.NodeSsh_NoKey, "pbs-01", null, _Now, _Fresh, _Paris);
        var notSet = MaintenanceHostBackupRules.Verdict(12, "Aucun stockage PBS", null, null, _Now, _Fresh, _Paris);

        Assert.Multiple(() =>
        {
            Assert.That(verdict, Is.EqualTo(new MaintenanceHostBackupDto { Needed = false, Impossible = true, Reason = Messages.NodeSsh_NoKey }));
            Assert.That(MaintenanceHostBackupRules.Line(verdict),
                Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Impossible, Messages.NodeSsh_NoKey)));
            Assert.That(MaintenanceHostBackupRules.Line(notSet),
                Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_NotNeeded, Messages.MaintenanceHostBackup_NotSet)),
                "sans PBS : toujours « non nécessaire : non réglée »");
        });
    }

    private static void Verdict_WhenACopyIsNewerThanTheSetting_ShouldNotBeNeededAndGiveItsTime()
    {
        // Night copy at 03:10 in Paris (02:10 UTC).
        var verdict = MaintenanceHostBackupRules.Verdict(12, null, "pbs-01", new DateTimeOffset(2026, 11, 5, 2, 10, 0, TimeSpan.Zero), _Now, _Fresh, _Paris);

        Assert.That(verdict.Needed, Is.False);
        Assert.That(verdict.Reason, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Fresh, Messages.HostBackup_Day_Night, "03:10")));
        Assert.That(MaintenanceHostBackupRules.Line(verdict), Does.StartWith(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_NotNeeded, "")));
    }

    private static void Verdict_WhenTheLastCopyIsOlderThanTheSetting_ShouldBeNeeded()
    {
        var verdict = MaintenanceHostBackupRules.Verdict(12, null, "pbs-01", _Now.AddHours(-30), _Now, _Fresh, _Paris);

        Assert.That(verdict, Is.EqualTo(new MaintenanceHostBackupDto { Needed = true, Reason = string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_ToPbs, "pbs-01") }));
        Assert.That(MaintenanceHostBackupRules.Line(verdict), Is.EqualTo(verdict.Reason));
    }

    private static void Verdict_WhenPackagesAreUnreadableAndNoCopy_ShouldBeNeeded()
    {
        Assert.That(MaintenanceHostBackupRules.NeedsCard(null), Is.True);
        Assert.That(MaintenanceHostBackupRules.Verdict(null, null, "pbs-01", null, _Now, _Fresh, _Paris).Needed, Is.True);
    }

    private static void Effective_WhenTheSettingIsOffOrNoUpdate_ShouldRemoveTheStepOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceHostBackupRules.Effective(MaintenanceOperations.All, enabled: true), Is.EqualTo(MaintenanceOperations.All));
            Assert.That(MaintenanceHostBackupRules.Effective(MaintenanceOperations.All, enabled: false),
                Is.EqualTo(MaintenanceOperations.All & ~MaintenanceOperations.BackupHost));
            Assert.That(MaintenanceHostBackupRules.Effective(MaintenanceOperations.BackupHost | MaintenanceOperations.Reboot, enabled: true),
                Is.EqualTo(MaintenanceOperations.Reboot));
            Assert.That(MaintenanceHostBackupRules.Effective(MaintenanceOperations.Update, enabled: true), Is.EqualTo(MaintenanceOperations.Update),
                "décochée par la personne : jamais remise");
        });
    }

    private static void Presets_WhenTheyUpdate_ShouldBackUpTheHostAndNeverWithoutUpdate()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceOperations.All.HasFlag(MaintenanceOperations.BackupHost), Is.True, "mettre à jour puis redémarrer");
            Assert.That(MaintenancePlanner.UpdateOnly, Is.EqualTo(MaintenanceOperations.BackupHost | MaintenanceOperations.Update), "mettre à jour seulement");
            Assert.That(MaintenancePlanner.UpdateEmptyNode.HasFlag(MaintenanceOperations.BackupHost), Is.True, "nœud déjà vide");
            foreach (var preset in new[] { MaintenancePlanner.RebootOnly, MaintenancePlanner.MoveOnly, MaintenancePlanner.ShutdownOnly, MaintenancePlanner.EvacuateOnly, MaintenancePlanner.ReturnOnly })
                Assert.That(preset.HasFlag(MaintenanceOperations.BackupHost), Is.False, preset.ToString());
            Assert.That(MaintenancePlanner.Order.ToList().IndexOf(MaintenanceOperations.BackupHost) + 1, Is.EqualTo(MaintenancePlanner.Order.ToList().IndexOf(MaintenanceOperations.Update)));
            Assert.That(MaintenancePlanner.FrisePerRow(MaintenancePlanner.ColumnCount), Is.EqualTo(MaintenancePlanner.ColumnCount), "la frise tient sur une rangée");
            Assert.That(MaintenancePlanner.Verbs(MaintenanceOperations.All), Does.Not.Contain(MaintenanceOperations.BackupHost), "titre du job inchangé");
        });
    }

    private static void Plan_WhenTheHostIsBackedUp_ShouldPlaceTheStepJustBeforeTheUpdateWithItsVerdict()
    {
        var notNeeded = new MaintenanceHostBackupDto { Reason = Messages.MaintenanceHostBackup_NothingToUpdate };
        var facts = new MaintenanceFacts(false, false, false, 0, 0, 0, MaintenanceUpdateMode.Ssh, MaintenanceRebootMode.IfRequired, false, false, 1,
            UpdateInPlace: true, HostBackup: notNeeded);

        var plan = MaintenancePlanner.Plan("pve1", MaintenancePlanner.UpdateOnly, facts);

        Assert.That(plan.Select(p => p.Operation), Is.EqualTo(new[] { MaintenanceOperations.None, MaintenanceOperations.BackupHost, MaintenanceOperations.Update }));
        Assert.That(plan[1].Label, Is.EqualTo(Messages.Maintenance_Op_BackupHost));
        Assert.That(plan[1].Actions, Is.EqualTo(new[] { MaintenanceHostBackupRules.Line(notNeeded) }));
    }

    private static void Normalize_WhenTheUpdateIsUnchecked_ShouldRemoveTheHostBackupSilently()
    {
        var (operations, adjustments) = MaintenancePlanner.Normalize(MaintenanceOperations.BackupHost | MaintenanceOperations.Reboot, nodeEmpty: true, pendingReturn: 0);

        Assert.That(operations, Is.EqualTo(MaintenanceOperations.Reboot));
        Assert.That(adjustments, Is.Empty);
        Assert.That(MaintenancePlanner.Normalize(MaintenanceOperations.All, nodeEmpty: true, pendingReturn: 0).Operations.HasFlag(MaintenanceOperations.BackupHost), Is.True);
    }

    private static void Choices_WhenTheCopyFails_ShouldOfferRetryThenContinueWithoutBackup()
    {
        var choices = MaintenanceHostBackupRules.Choices();

        Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { MaintenanceHostBackupRules.Retry, MaintenanceHostBackupRules.Continue }));
        Assert.That(choices[1].Danger, Is.True);
        Assert.That(MaintenanceHostBackupRules.Instruction("pve1", "PBS injoignable"), Does.Contain("pve1").And.Contain("PBS injoignable"));
    }
}
