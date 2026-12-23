using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Maintenance wizard: "Evacuate" mode, warning under its name and title
///     "with warnings", reason of the refusal stated once, English, node without KVM in the plan, audit of "Unschedule".
/// </summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class MaintenanceCheckMessagesTests
{
    private static MaintenancePreviewDto Preview(IReadOnlyList<MaintenanceCheckDto> checks, IReadOnlyList<MaintenanceGuestDto>? guests = null, string? blocked = null) =>
        new()
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo1", Checks = checks, Guests = guests ?? [], Blocked = blocked
        };

    [Test]
    public void Node_WhenEvacuateNamesTheVmsInTheMessageOnly_ShouldNotSayThemTwice()
    {
        // "Evacuate": "will be attempted" and "will stay" name the VMs in their text (Mentions), without pills (empty Guests).
        var tried = new MaintenanceCheckDto
        {
            Code = "move-tried", Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Info,
            Message = "1 VM en marche sera tentée hors de pve-demo1 : lab-notif.", Mentions = ["lab-notif"]
        };
        var stay = new MaintenanceCheckDto
        {
            Code = MaintenancePlanner.NonMigratableCode, Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Warning,
            Message = "1 VM en marche restera sur pve-demo1 : guac-demo.", Mentions = ["guac-demo"]
        };
        var preview = Preview([tried, stay],
        [
            new MaintenanceGuestDto { VmId = 230, Name = "lab-notif", Status = "running", Blocker = MaintenanceBlocker.NoRoom },
            new MaintenanceGuestDto { VmId = 217, Name = "guac-demo", Status = "running", Blocker = MaintenanceBlocker.NoRoom }
        ]);

        var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, preview, shutdownAll: false, nodeGoesDown: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Lines.Select(l => l.Label), Does.Not.Contain(Messages.Maintenance_Check_NonMigratable));
            Assert.That(result.Lines.Select(l => l.Label), Does.Contain("lab-notif (230)").And.Contain("guac-demo (217)"));
        });
    }

    [Test]
    public void Node_WhenTheOnlyProblemIsAWarning_ShouldKeepItUnderItsCheckAndSayWithWarnings()
    {
        var kvm = new MaintenanceCheckDto
        {
            Code = "kvm", Label = Messages.Maintenance_Check_Kvm, Status = MaintenanceCheckStatus.Warning,
            Message = "KVM indisponible, aucune VM ne peut y démarrer : pve-demo3 ne reçoit rien."
        };
        var ceph = new MaintenanceCheckDto { Code = "ceph", Label = "Ceph", Status = MaintenanceCheckStatus.Ok, Message = "HEALTH_OK" };

        var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, Preview([kvm, ceph]), shutdownAll: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary, Is.EqualTo(Messages.ClusterSimulation_PassWarnings), "même titre que le verdict du plan");
            Assert.That(result.Status, Is.EqualTo(MaintenanceCheckStatus.Warning));
            Assert.That(result.Lines.Select(l => l.Label), Does.Contain(Messages.Maintenance_Check_Kvm), "sous son nom");
            Assert.That(result.Lines.Select(l => l.Label), Does.Not.Contain("pve-demo1"), "jamais sous le nom du nœud");
            Assert.That(result.Lines.Count(l => l.Reason == kvm.Message), Is.EqualTo(1));
        });
    }

    [Test]
    public void Node_WhenNothingIsWrong_ShouldStillSayItPasses()
    {
        var ceph = new MaintenanceCheckDto { Code = "ceph", Label = "Ceph", Status = MaintenanceCheckStatus.Ok, Message = "HEALTH_OK" };

        var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, Preview([ceph]), shutdownAll: false);

        Assert.That(result.Summary, Is.EqualTo(Messages.ClusterSimulation_Pass));
    }

    [Test]
    public void Node_WhenThePreviewRefuses_ShouldSayTheReasonOnceInTheTitle()
    {
        const string reason = "Rien à mettre à jour sur pve-demo3 : aucun paquet en attente.";
        var kvm = new MaintenanceCheckDto { Code = "kvm", Label = Messages.Maintenance_Check_Kvm, Status = MaintenanceCheckStatus.Warning, Message = "KVM indisponible." };
        var blockingCheck = new MaintenanceCheckDto { Code = "rights", Label = Messages.Maintenance_Check_Rights, Status = MaintenanceCheckStatus.Blocking, Message = "Droit manquant." };

        var nothing = ClusterSimulationRules.Node("pve-demo3", armed: true, null, Preview([kvm], blocked: reason), shutdownAll: false);
        var check = ClusterSimulationRules.Node("pve-demo3", armed: true, null, Preview([kvm, blockingCheck], blocked: blockingCheck.Message), shutdownAll: false);

        Assert.Multiple(() =>
        {
            Assert.That(nothing.Summary, Does.Contain(reason));
            Assert.That(nothing.Lines.Where(l => l.Reason.Contains(reason, StringComparison.Ordinal)), Is.Empty, "pas de ligne « pve-demo3 » au même texte");
            Assert.That(nothing.Lines.Select(l => l.Label), Does.Contain(Messages.Maintenance_Check_Kvm), "l'avertissement reste sous son nom");
            Assert.That(check.Lines.Where(l => l.Reason == blockingCheck.Message), Is.Empty, "la vérification qui refuse est dite par le titre");
            Assert.That(MaintenanceWizardLabelRules.TestSaysIt(nothing, reason), Is.True, "pas répétée sous la carte");
            Assert.That(MaintenanceWizardLabelRules.TestSaysIt(null, reason), Is.False, "sans test, la raison reste sous la carte");
        });
    }

    [Test]
    public void RepeatsResultLines_WhenEveryNamedVmHasItsOwnLine_ShouldHideTheCheckFromTheDetail()
    {
        var guests = new[] { new MaintenanceGuestDto { VmId = 217, Name = "guac-demo", Status = "running", Blocker = MaintenanceBlocker.NoRoom } };
        var preview = Preview([], guests);
        var tried = new MaintenanceCheckDto
        {
            Code = "move-tried", Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Info, Message = "guac-demo sera tentée.", Mentions = ["guac-demo"]
        };
        var other = tried with { Mentions = ["guac-demo", "lab-autre"] };
        var blocking = tried with { Status = MaintenanceCheckStatus.Blocking };

        Assert.Multiple(() =>
        {
            Assert.That(ClusterSimulationRules.RepeatsResultLines(preview, tried), Is.True);
            Assert.That(ClusterSimulationRules.RepeatsResultLines(preview, other), Is.False, "une VM sans ligne reste nommée");
            Assert.That(ClusterSimulationRules.RepeatsResultLines(preview, blocking), Is.False, "le refus reste dit");
        });
    }

    [Test]
    public void Node_WhenTheDatacenterRefuses_ShouldKeepTheNodeReasonAsALine()
    {
        var blockingCheck = new MaintenanceCheckDto { Code = "rights", Label = Messages.Maintenance_Check_Rights, Status = MaintenanceCheckStatus.Blocking, Message = "Droit manquant." };

        var result = ClusterSimulationRules.Node("pve-demo3", armed: true, "Autre maintenance en cours.", Preview([blockingCheck], blocked: blockingCheck.Message),
            shutdownAll: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Summary, Does.Contain("Autre maintenance en cours."));
            Assert.That(result.Lines.Count(l => l.Reason == "Autre maintenance en cours."), Is.Zero, "dite par le titre seulement");
            Assert.That(result.Lines.Count(l => l.Reason == blockingCheck.Message), Is.EqualTo(1), "la 2e raison dite une fois");
        });
    }

    [Test]
    [SetCulture("en-GB")]
    [SetUICulture("en-GB")]
    public void English_WhenTheFlowCountsVms_ShouldUseThePluralAndTheStoppedVmWordOrder()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceWizardLabelRules.VmWord(11), Is.EqualTo("VMs"), "« 3 + 8 VMs »");
            Assert.That(MaintenanceWizardLabelRules.VmWord(1), Is.EqualTo("VM"));
            Assert.That(Text.T("VM arrêtée"), Is.EqualTo("stopped VM"), "légende du schéma");
            Assert.That(Messages.ClusterSimulation_PassWarnings, Is.EqualTo("It passes, with warnings"));
            Assert.That(AuditDisplay.ActionLabel(AuditActions.MaintenanceUnschedule), Is.EqualTo("Maintenance unscheduled"));
        });
    }

    [Test]
    public void VmWord_WhenFrench_ShouldStayVm() => Assert.That(MaintenanceWizardLabelRules.VmWord(11), Is.EqualTo("VM"));

    [Test]
    public void Plan_WhenTheNodeHasNoKvm_ShouldSayItsVmsStayWhereTheyAre()
    {
        static IReadOnlyList<string> Return(int pending, bool noKvm) => MaintenancePlanner.Plan("pve-demo3", MaintenancePlanner.ReturnOnly,
                new MaintenanceFacts(false, false, false, 0, 0, pending, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1, NoKvm: noKvm))
            .Single(p => p.Operation == MaintenanceOperations.Return).Actions;

        Assert.Multiple(() =>
        {
            Assert.That(Return(12, noKvm: true), Has.Member(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_ReturnNoKvm, 12, "pve-demo3")));
            Assert.That(Return(12, noKvm: true), Has.None.Contains("Ramener"));
            Assert.That(Return(12, noKvm: false), Has.Member(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_Return, 12, "pve-demo3")));
            Assert.That(Return(0, noKvm: false), Has.Member(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Plan_ReturnNone, "pve-demo3")),
                "jamais « Ramener 0 VM »");
        });
    }

    [Test]
    public void KvmSelfCheck_WhenNothingLeaves_ShouldNotSayTheVmsCannotComeBack()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeKvmRules.SelfCheck("pve-demo3", guestsLeave: false), Does.Not.Contain("revenir"), "« Mettre à jour seulement » : rien ne part");
            Assert.That(NodeKvmRules.SelfCheck("pve-demo3", guestsLeave: true), Does.Contain("revenir"));
            Assert.That(MaintenanceWizardLabelRules.MigratedFate("pve-demo3", noKvm: true), Does.Contain("restent où elles sont").And.Contain("KVM"));
            Assert.That(MaintenanceWizardLabelRules.MigratedFate("pve-demo3", noKvm: false), Does.Contain("reviennent sur pve-demo3"));
        });
    }

    [Test]
    public void Unschedule_ShouldBeAuditedApartFromSchedule()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.ActionLabel(AuditActions.MaintenanceUnschedule), Is.EqualTo("Maintenance déprogrammée"));
            Assert.That(AuditDisplay.ActionLabel(AuditActions.MaintenanceSchedule), Is.EqualTo("Maintenance programmée"));
            Assert.That(OperationCodes.ForAudit(AuditActions.MaintenanceUnschedule, AuditEntityTypes.Node)?.ToString(), Is.EqualTo(OperationCodes.MaintenanceScheduled.ToString()), "même fonction 87");
        });
    }
}
