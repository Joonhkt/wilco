using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Arrows of numeric fields (pure core StepperRules).</summary>
[TestFixture]
public sealed class StepperRulesTests
{
    [Test]
    public void Up_WhenTheFieldIsEmpty_ShouldStartAtTheAnnouncedDefaultNotAtZero()
    {
        // "+" on the empty shutdown timeout started from 0 s (immediate forced stop), the announced default is 180 s.
        Assert.Multiple(() =>
        {
            Assert.That(StepperRules.Up(null, 30, 0, 7200, StartupRules.DefaultDown), Is.EqualTo(StartupRules.DefaultDown));
            Assert.That(StepperRules.Down(null, 30, 0, 7200, StartupRules.DefaultDown), Is.EqualTo(StartupRules.DefaultDown));
            Assert.That(StepperRules.Up(null, 10, 0, 7200), Is.EqualTo(0), "sans départ : le minimum, comme avant");
            Assert.That(StepperRules.Up(StartupRules.DefaultDown, 30, 0, 7200, StartupRules.DefaultDown), Is.EqualTo(StartupRules.DefaultDown + 30), "champ rempli : le pas");
            Assert.That(StepperRules.Up(null, 30, 0, 100, 180), Is.EqualTo(100), "borné par le maximum");
        });
    }
}
