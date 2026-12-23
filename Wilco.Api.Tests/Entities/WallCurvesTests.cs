using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Times under the Chart block of a wall: over 24 h, both ends fell on the same time ("22:32 … 22:32").</summary>
[TestFixture]
public sealed class WallCurvesTests
{
    [TestCase(1, "HH:mm")]
    [TestCase(6, "HH:mm")]
    [TestCase(24, "dd/MM HH:mm")]
    [TestCase(168, "dd/MM")]
    public void AxisFormat_WhenTheWindowIsChosen_ShouldShowTheDayWhenTheHoursRepeat(int hours, string expected) =>
        Assert.That(WallCurves.AxisFormat(TimeSpan.FromHours(hours)), Is.EqualTo(expected));

    [Test]
    public void AxisFormat_WhenTheWindowIs24Hours_ShouldGiveTwoDifferentEnds()
    {
        var to = new DateTimeOffset(2026, 11, 11, 22, 32, 0, TimeSpan.Zero);
        var format = WallCurves.AxisFormat(TimeSpan.FromHours(24));

        Assert.That(to.AddHours(-24).ToString(format, System.Globalization.CultureInfo.InvariantCulture),
            Is.Not.EqualTo(to.ToString(format, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
