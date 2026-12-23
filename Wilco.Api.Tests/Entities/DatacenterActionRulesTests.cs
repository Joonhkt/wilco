using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Who sees the actions of a datacenter's header, of the Docker "…" menu and of the Tools page: without the right, the action is hidden.</summary>
[TestFixture]
public sealed class DatacenterActionRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CanChooseInInventory_WhenNoBulkFunction_ShouldHideTheDeadEndLinks", CanChooseInInventory_WhenNoBulkFunction_ShouldHideTheDeadEndLinks),
            ("CanChooseInInventory_WhenOneBulkFunction_ShouldShowIt", CanChooseInInventory_WhenOneBulkFunction_ShouldShowIt),
            ("ShowsMassMenu_WhenNeitherPowerNorInventoryChoice_ShouldHideTheMenu", ShowsMassMenu_WhenNeitherPowerNorInventoryChoice_ShouldHideTheMenu),
            ("HasDockerRowMenuItems_WhenReadOnly_ShouldHideTheEmptyMenu", HasDockerRowMenuItems_WhenReadOnly_ShouldHideTheEmptyMenu),
            ("ToolCapability_WhenNodeToolOrBulkTool_ShouldNameWhatTheApiChecks", ToolCapability_WhenNodeToolOrBulkTool_ShouldNameWhatTheApiChecks));

        void CanChooseInInventory_WhenNoBulkFunction_ShouldHideTheDeadEndLinks()
        {
            // Read-only: Infrastructure (see) only, no write function.
            Assert.That(DatacenterActionRules.CanChooseInInventory(capability => capability == Capabilities.Infrastructure), Is.False);
        }

        void CanChooseInInventory_WhenOneBulkFunction_ShouldShowIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterActionRules.CanChooseInInventory(capability => capability == Capabilities.VmBackups), Is.True);
                Assert.That(DatacenterActionRules.CanChooseInInventory(capability => capability == Capabilities.VmHa), Is.True);
            });
        }

        void ShowsMassMenu_WhenNeitherPowerNorInventoryChoice_ShouldHideTheMenu()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterActionRules.ShowsMassMenu(false, false), Is.False);
                Assert.That(DatacenterActionRules.ShowsMassMenu(true, false), Is.True);
                Assert.That(DatacenterActionRules.ShowsMassMenu(false, true), Is.True);
            });
        }

        void HasDockerRowMenuItems_WhenReadOnly_ShouldHideTheEmptyMenu()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterActionRules.HasDockerRowMenuItems(false, false, false, true, true), Is.False);
                Assert.That(DatacenterActionRules.HasDockerRowMenuItems(false, false, true, false, false), Is.False, "console sans journaux ni terminal");
                Assert.That(DatacenterActionRules.HasDockerRowMenuItems(false, false, true, true, false), Is.True);
                Assert.That(DatacenterActionRules.HasDockerRowMenuItems(true, false, false, false, false), Is.True);
                Assert.That(DatacenterActionRules.HasDockerRowMenuItems(false, true, false, false, false), Is.True);
            });
        }

        void ToolCapability_WhenNodeToolOrBulkTool_ShouldNameWhatTheApiChecks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterActionRules.ToolCapability(true), Is.EqualTo(Capabilities.NodesMaintenance));
                Assert.That(DatacenterActionRules.ToolCapability(false), Is.EqualTo(Capabilities.Tools));
            });
        }
    }
}
