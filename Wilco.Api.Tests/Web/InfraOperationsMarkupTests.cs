namespace Wilco.Api.Tests.Web;

/// <summary>Inventory and "running" lists: guards read in the component code.</summary>
[TestFixture]
public sealed class InfraOperationsMarkupTests
{
    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    [Test]
    public void MixedPower_WhenVmsAndContainersAreShutDown_ShouldAskTheOsDelayAndSendItForTheVms()
    {
        var code = Read("Pages", "Vms", "VmInventory.Actions.razor.cs");
        var mixed = code[code.IndexOf("private async Task MixedPowerAsync", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(mixed, Does.Contain("ShutdownChoice: action == PowerAction.Shutdown && guests.Count > 0"), "délai et coupure forcée proposés");
            Assert.That(mixed, Does.Contain("Targets = Targets(guests), TimeoutSeconds = _Runner.ChosenShutdown?.TimeoutSeconds, ForceStop = _Runner.ChosenShutdown?.ForceStop ?? false"),
                "et envoyés avec l'action groupée des VM");
            Assert.That(mixed, Does.Contain("if (action == PowerAction.Shutdown && guests.Count > 0 && containers > 0)\n            notes.Add(Messages.Ui_Bulk_ShutdownVmsOnly);"),
                "la fenêtre dit que délai et coupure forcée ne valent que pour les VM");
        });
    }

    [Test]
    public void OngoingWidget_WhenAJobWaitsForAPerson_ShouldNotOfferToHideItLikeTheOperationsMenu()
    {
        var widget = Read("Shared", "Components", "Widgets", "OngoingWidget.razor");

        Assert.That(widget, Does.Contain("@if (!job.IsWaiting)\n                        {\n                            <HideOperationMenu Job=\"job\"/>"));
    }

    [Test]
    public void OperationsMenu_WhenALineGroupsSeveralTasks_ShouldNotOfferToHideOnlyOneOfThem()
    {
        var menu = Read("Shared", "Components", "Layout", "OperationsMenu.razor");

        Assert.That(menu, Does.Contain("else if (!entry.IsJob && entry.Tasks is [{ IsFinished: false } single])\n                {\n                    <HideOperationMenu RunningTask=\"single\"/>"));
    }
}
