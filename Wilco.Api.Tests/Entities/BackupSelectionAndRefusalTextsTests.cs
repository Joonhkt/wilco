using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>Selection of a backup, maintenance test and audit texts: defects fixed, each kept by a test.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class BackupSelectionAndRefusalTextsTests
{
    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([DemoCompose.Root, .. parts]));

    [Test]
    public void InitialSelection_WhenTheJobIsNew_ShouldStartOnChosenVmsNeverOnAll()
    {
        var existing = new BackupJobDto { Id = "j", Schedule = "21:00", Enabled = true, Storage = "pbs", Selection = BackupSelection.All };

        Assert.Multiple(() =>
        {
            Assert.That(BackupJobRules.InitialSelection(null), Is.EqualTo(BackupSelection.VmIds));
            Assert.That(BackupJobRules.InitialSelection(existing), Is.EqualTo(BackupSelection.All), "une tâche existante garde sa sélection");
            Assert.That(Source("Wilco.Web", "Pages", "Datacenters", "BackupJobDialog.razor"),
                Does.Contain("_Selection = BackupJobRules.InitialSelection(editing);"), "la fenêtre ne pose plus « Toutes » d'office");
        });
    }

    [Test]
    public void BackupJob_WhenNewAndNoVmIsChosen_ShouldBeRefusedNotSavedAsAll()
    {
        var request = new BackupJobRequest { Schedule = "21:00", Storage = "pbs", Selection = BackupJobRules.InitialSelection(null) };

        Assert.That(global::Entities.Validation.ProxmoxValidator.BackupJob(request, true), Does.StartWith("Nom : une lettre, puis lettres, chiffres, « - » ou « _ » (2 à"));
    }

    [Test]
    public void Node_WhenTheNonMigratableCheckNamesVmsThatHaveTheirLine_ShouldNotSayThemTwice()
    {
        var check = new MaintenanceCheckDto
        {
            Code = MaintenancePlanner.NonMigratableCode, Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Info,
            Message = "2 VM en marche seront tentées hors de pve-demo1", Guests = ["app-demo1", "guac-demo"]
        };
        var other = new MaintenanceCheckDto { Code = "ceph", Label = "Ceph", Status = MaintenanceCheckStatus.Ok, Message = "HEALTH_OK" };
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo1", Checks = [check, other],
            Guests =
            [
                new MaintenanceGuestDto { VmId = 214, Name = "app-demo1", Status = "running", Blocker = MaintenanceBlocker.NoRoom },
                new MaintenanceGuestDto { VmId = 217, Name = "guac-demo", Status = "running", Blocker = MaintenanceBlocker.NoRoom }
            ]
        };

        var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, preview, shutdownAll: false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Lines.Select(l => l.Label), Does.Not.Contain(Messages.Maintenance_Check_NonMigratable));
            Assert.That(result.Lines.Select(l => l.Label), Does.Contain("app-demo1 (214)").And.Contain("guac-demo (217)").And.Contain("Ceph"));
        });
    }

    [Test]
    public void Node_WhenTheNonMigratableCheckNamesAVmWithoutItsLine_ShouldKeepTheCheck()
    {
        var check = new MaintenanceCheckDto
        {
            Code = MaintenancePlanner.NonMigratableCode, Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Info,
            Message = "1 VM restera", Guests = ["dehors"]
        };
        var preview = new MaintenancePreviewDto { Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo1", Checks = [check] };

        var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, preview, shutdownAll: false);

        Assert.That(result.Lines.Select(l => l.Label), Does.Contain(Messages.Maintenance_Check_NonMigratable));
    }

    [Test]
    public void Wizard_WhenTestThenStartIsHeldByChoices_ShouldKeepTheReasonInTheResultCard()
    {
        var code = Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.cs");
        var razor = Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Contain("_HeldForChoices = true;"));
            Assert.That(code, Does.Contain("_Toasts.ShowWarning(HeldForChoicesText);"));
            Assert.That(razor, Does.Contain("@if (_HeldForChoices)").And.Contain("@HeldForChoicesText"));
        });
    }

    [Test]
    public void EntityName_WhenALocalPasswordWasRefused_ShouldSayItInWordsNotTheRoute()
    {
        AuditEntryDto Entry(string action, string type, string id) => new() { Action = action, EntityType = type, EntityId = id };

        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.EntityName(Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, "POST /api/auth/local/verify")),
                Is.EqualTo(Messages.Audit_Target_LocalLoginRefused).And.EqualTo("Connexion refusée (compte local)"));
            Assert.That(AuditDisplay.EntityName(Entry(AuditActions.AccessDenied, AuditEntityTypes.Security, "GET /api/vms")), Is.Null, "une autre route reste telle quelle");
            Assert.That(AuditDisplay.EntityName(Entry(AuditActions.Create, AuditEntityTypes.Security, "POST /api/auth/local/verify")), Is.Null);
        });
    }

    [Test]
    public void LocalLoginRefusedText_WhenEnglish_ShouldBeTranslated()
    {
        var english = Messages.ResourceManager.GetString(nameof(Messages.Audit_Target_LocalLoginRefused), CultureInfo.GetCultureInfo("en"));

        Assert.That(english, Is.EqualTo("Sign-in refused (local account)"));
    }
}
