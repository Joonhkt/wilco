using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tools of a limited account: only "VM object" tools, with the function of their action on each VM.</summary>
[TestFixture]
public sealed class ToolPerimeterRulesTests
{
    [Test]
    public void LaunchFunctions_ShouldOpenOnlyGuestToolsWithTheFunctionOfTheirGesture() =>
        Assert.Multiple(() =>
        {
            Assert.That(ToolPerimeterRules.LaunchFunctions(ToolIds.Onboot, false), Is.EqualTo(new[] { Capabilities.VmConfig }));
            Assert.That(ToolPerimeterRules.LaunchFunctions(ToolIds.OsType, true), Is.EqualTo(new[] { Capabilities.VmConfig, Capabilities.VmPower }),
                "type d'OS qui redémarre : aussi le cycle de vie");
            Assert.That(ToolPerimeterRules.LaunchFunctions(ToolIds.DiskMove, true), Is.EqualTo(new[] { Capabilities.VmDisks }));
            foreach (var tool in new[] { ToolIds.Ha, ToolIds.Evacuate, ToolIds.ReturnGuests, ToolIds.Rebalance, ToolIds.QemuRefresh, ToolIds.CpuBulk, ToolIds.RamReclaim })
                Assert.That(ToolPerimeterRules.GuestFunction(tool), Is.Null, tool);
        });
}
