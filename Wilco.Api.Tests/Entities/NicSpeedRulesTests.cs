using System.Globalization;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NicSpeedRulesTests
{
    [Test]
    public void Parse_WhenSomeLinesAreZeroOrBroken_ShouldKeepOnlyPositiveSpeeds()
    {
        var speeds = NicSpeedRules.Parse("nic=eno1 speed=10000\nnic=eno2 speed=0\nbruit\nnic=ens3 speed=2500\r\nnic= speed=100\nnic=eno4 speed=-1\n");

        Assert.That(speeds, Is.EquivalentTo(new Dictionary<string, int> { ["eno1"] = 10000, ["ens3"] = 2500 }));
    }

    [Test]
    public void Parse_WhenOutputIsNull_ShouldBeEmpty() => Assert.That(NicSpeedRules.Parse(null), Is.Empty);

    [TestCase(10000, "10 Gb/s")]
    [TestCase(2500, "2.5 Gb/s")]
    [TestCase(1000, "1 Gb/s")]
    [TestCase(100, "100 Mb/s")]
    [TestCase(0, "")]
    public void Text_ShouldWriteGigabitsFromAThousandAndMegabitsBelow(int mbps, string expected) =>
        Assert.That(NicSpeedRules.Text(mbps, CultureInfo.InvariantCulture), Is.EqualTo(expected));

    [Test]
    public void Text_WhenNoSpeed_ShouldBeEmpty() => Assert.That(NicSpeedRules.Text(null, CultureInfo.InvariantCulture), Is.Empty);
}
