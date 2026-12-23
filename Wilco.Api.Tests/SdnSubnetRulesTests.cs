using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests;

[TestFixture]
public sealed class SdnSubnetRulesTests
{
    [Test]
    public void Free_WhenGatewayDhcpAndTaken_ShouldCountThemAsTaken()
    {
        var result = SdnSubnetRules.Free("10.0.0.0/24", "10.0.0.1", [new SdnDhcpRange("10.0.0.100", "10.0.0.109")], new HashSet<string> { "10.0.0.1", "10.0.0.5", "10.0.0.105", "10.0.100.5" });

        Assert.That(result, Is.EqualTo((253 - 10 - 1, 254)));
    }

    [Test]
    public void Free_WhenTooSmallOrInvalid_ShouldBeNull()
    {
        Assert.That(SdnSubnetRules.Free("10.0.0.0/31", null, [], new HashSet<string>()), Is.Null);
        Assert.That(SdnSubnetRules.Free("n'importe quoi", null, [], new HashSet<string>()), Is.Null);
    }

    [Test]
    public void IsLow_WhenUnderThreshold_ShouldBeTrue()
    {
        Assert.That(SdnSubnetRules.IsLow(12, 254, 10), Is.True);
        Assert.That(SdnSubnetRules.IsLow(40, 254, 10), Is.False);
    }
}
