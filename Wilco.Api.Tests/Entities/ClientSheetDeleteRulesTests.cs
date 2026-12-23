using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientSheetDeleteRulesTests
{
    [Test]
    public void Blocker_WhenTheClientWasNeverDeployed_ShouldAllowTheDeletion() =>
        Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 0, false, false, false, false), Is.Null);

    [Test]
    public void Blocker_WhenSomethingTiesTheSheetToARealClient_ShouldRefuseWithTheReason()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", true, 0, false, false, false, false), Does.Contain("détruit"));
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 3, false, false, false, false), Does.Contain("VM"));
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 0, true, false, false, false), Does.Contain("déjà été déployé"));
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 0, false, true, false, false), Does.Contain("en cours"));
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 0, false, false, true, false), Does.Contain("sondes"));
            Assert.That(ClientSheetDeleteRules.Blocker("Delta", false, 0, false, false, false, true), Does.Contain("portail"));
        });
    }

    [Test]
    public void Confirmed_WhenTheNameIsRetyped_ShouldFollowTheSharedRule()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClientSheetDeleteRules.Confirmed("Delta Conseil", " delta conseil "), Is.True);
            Assert.That(ClientSheetDeleteRules.Confirmed("Delta Conseil", "delta"), Is.False);
            Assert.That(ClientSheetDeleteRules.Confirmed("Delta Conseil", null), Is.False);
        });
    }
}
