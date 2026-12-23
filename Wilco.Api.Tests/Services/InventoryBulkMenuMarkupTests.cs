using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Bulk action bar of the inventory: the "⋯" menu is shown on desktop for each action it carries.</summary>
[TestFixture]
public sealed partial class InventoryBulkMenuMarkupTests
{
    [GeneratedRegex(@"MenuOnDesktop=""@\((?<condition>[^\r\n]*)\)""")]
    private static partial Regex MenuCondition();

    [GeneratedRegex(@"<Menu>(?<body>.*?)</Menu>", RegexOptions.Singleline)]
    private static partial Regex MenuBody();

    [Test]
    public void BulkMenu_WhenLimitedRights_ShouldOfferScheduleAndFirewall()
    {
        var markup = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor"));
        var condition = MenuCondition().Match(markup).Groups["condition"].Value;
        var menu = MenuBody().Match(markup).Groups["body"].Value;

        Assert.Multiple(() =>
        {
            Assert.That(menu, Does.Contain("UserRoles.ManageFirewall").And.Contain("UserRoles.ScheduleActions").And.Contain("PlansOnPart()"));
            Assert.That(condition, Does.Contain("UserRoles.ManageFirewall"), "le menu s'ouvre pour qui n'a que le pare-feu");
            Assert.That(condition, Does.Contain("UserRoles.ScheduleActions").And.Contain("PlansOnPart()"), "et pour qui n'a que la programmation");
        });
    }

    [Test]
    public void BulkMenu_WhenEachItemHasItsOwnRight_ShouldBeInTheDesktopCondition()
    {
        var markup = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms", "VmInventory.razor"));
        var condition = MenuCondition().Match(markup).Groups["condition"].Value;
        var menu = MenuBody().Match(markup).Groups["body"].Value;

        // The phone-only actions (power, backup, snapshot) have their button in the bar on desktop.
        var forMenu = Regex.Matches(menu, @"Can\(context\.User, UserRoles\.(\w+)\)").Select(m => m.Groups[1].Value).Distinct()
            .Where(r => r is not ("PowerVm" or "BackupVm" or "SnapshotVm")).ToList();

        Assert.That(forMenu.Where(r => !condition.Contains($"UserRoles.{r}", StringComparison.Ordinal)), Is.Empty);
    }
}
