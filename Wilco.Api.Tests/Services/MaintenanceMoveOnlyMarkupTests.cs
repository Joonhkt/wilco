namespace Wilco.Api.Tests.Services;

/// <summary>Screen-side fixes: what is checked in the page sources.</summary>
[TestFixture]
public sealed class MaintenanceMoveOnlyMarkupTests
{
    [Test]
    public void MaintenancePlan_WhenMoveOnly_ShouldNeverStopLocalDiskVmsAndSayItInTheWizard()
    {
        var plan = Read("Wilco.Api", "Services", "MaintenanceService.Plan.cs");
        var wizard = Wizard();

        Assert.Multiple(() =>
        {
            Assert.That(plan, Does.Contain("!KeptRunning(item, request) && (request.ShutdownVmIds.Contains(item.VmId) || LeftOnLocalDisk(item, request))"));
            Assert.That(plan, Does.Contain("!Leaves(item, request) && !KeptRunning(item, request)").And.Contain("preview.Items.Where(i => WillStop(i, run.Request, haTaken))"), "pas d'arrêt dans le plan");
            Assert.That(wizard, Does.Contain("T(\"Reste sur place\")"), "la liste des VM sur disque local dit « reste sur place »");
            Assert.That(wizard, Does.Contain("T(\"Tout laisser sur place\")"));
        });
    }

    /// <summary>The maintenance wizard: markup, code (partial) and label cores.</summary>
    private static string Wizard() => string.Concat(Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"),
        Read("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.cs"),
        Read("Entities", "Services", "MaintenanceWizardLabelRules.cs"), Read("Entities", "Services", "MaintenanceWizardStepRules.cs"));

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
