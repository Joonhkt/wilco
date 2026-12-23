using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>The refusal of an out-of-range number (API, MCP tool, restore) gives both bounds: a number that is too big is not "100 or more".</summary>
[TestFixture]
public sealed class CloneVmIdRangeMessageTests
{
    [Test]
    public void VmIdRange_WhenTheNumberIsOutOfRange_ShouldNameBothLimits()
    {
        Assert.That(Messages.Clone_VmIdRange, Does.Contain(NewVmRules.MinVmId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .And.Contain(NewVmRules.MaxVmId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}
