using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class FunctionIconsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenCatalogFunction_ShouldHaveItsOwnIcon", Of_WhenCatalogFunction_ShouldHaveItsOwnIcon),
            ("Of_WhenUnknownFunction_ShouldFallBackToDefault", Of_WhenUnknownFunction_ShouldFallBackToDefault),
            ("Of_WhenKnownFunction_ShouldBeABootstrapIcon", Of_WhenKnownFunction_ShouldBeABootstrapIcon));

        void Of_WhenCatalogFunction_ShouldHaveItsOwnIcon() =>
            Assert.That(Capabilities.All.Except(FunctionIcons.Known), Is.Empty, "fonction sans icône : l'ajouter à FunctionIcons");

        void Of_WhenUnknownFunction_ShouldFallBackToDefault() =>
            Assert.That(FunctionIcons.Of("FonctionInconnue"), Is.EqualTo(FunctionIcons.Default));

        void Of_WhenKnownFunction_ShouldBeABootstrapIcon() =>
            Assert.That(FunctionIcons.Known.Select(FunctionIcons.Of), Has.All.StartsWith("bi-"));
    }
}
