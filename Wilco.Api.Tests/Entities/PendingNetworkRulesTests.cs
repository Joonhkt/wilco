using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Network change prepared on a node and not applied: what it refuses before a restart or a shutdown.</summary>
[TestFixture]
public sealed class PendingNetworkRulesTests
{
    [Test]
    public void Refusal_WhenAChangeWaitsOrTheNetworkIsNotRead_ShouldNameTheNodeAndLetACleanOneStop()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PendingNetworkRules.Refusal("pve1", false), Is.Null);
            Assert.That(PendingNetworkRules.Refusal("pve1", true), Does.Contain("pve1").And.Contain("sans retour automatique"));
            Assert.That(PendingNetworkRules.Refusal("pve1", null, "délai dépassé"), Does.Contain("pve1").And.Contain("délai dépassé"), "pas lu : refusé, avec la cause");
        });
    }
}
