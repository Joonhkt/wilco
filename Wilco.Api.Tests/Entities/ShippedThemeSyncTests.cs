using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ShippedThemeSyncTests
{
    [Test]
    public void Decide_WhenNoStoredTheme_ShouldImport() =>
        Assert.That(ShippedThemeSync.Decide(null, "abc123"), Is.EqualTo(ShippedThemeAction.Import));

    [Test]
    public void Decide_WhenStoredVersionDiffers_ShouldReplace() =>
        Assert.That(ShippedThemeSync.Decide("old", "abc123"), Is.EqualTo(ShippedThemeAction.Replace));

    [Test]
    public void Decide_WhenSameVersion_ShouldDoNothing() =>
        Assert.That(ShippedThemeSync.Decide("abc123", "abc123"), Is.EqualTo(ShippedThemeAction.None));

    [Test]
    public void Decide_WhenVersionDiffersOnlyByCase_ShouldReplace() =>
        Assert.That(ShippedThemeSync.Decide("ABC123", "abc123"), Is.EqualTo(ShippedThemeAction.Replace));
}
