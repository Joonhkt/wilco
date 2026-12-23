using System.Globalization;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reading pills of the home page: their name is read in the person's language.</summary>
[TestFixture]
public sealed class DashboardReadingLabelTests
{
    [TestCase(DashboardReadings.Capacity, "Capacity")]
    [TestCase(DashboardReadings.Direction, "Management")]
    [TestCase(DashboardReadings.Support, "Support")]
    public void Label_InEnglish_ShouldBeTranslated(string id, string expected)
    {
        using var _ = new CultureScope(new CultureInfo("en-GB"));

        Assert.That(Text.T(DashboardReadings.All.Single(r => r.Id == id).Label), Is.EqualTo(expected));
    }

    [Test]
    public void Label_WhenFrenchOrEnglish_ShouldNotUseTheGlobalDirectionKey()
    {
        var direction = DashboardReadings.All.Single(r => r.Id == DashboardReadings.Direction).Label;

        using (new CultureScope(new CultureInfo("fr-FR")))
            Assert.That(Text.T(direction), Is.EqualTo("Direction"));
        Assert.That(Text.English, Does.Not.ContainKey("Direction"), "la clé « Direction » traduirait aussi « Sens », dont l'anglais est « Direction »");
    }
}
