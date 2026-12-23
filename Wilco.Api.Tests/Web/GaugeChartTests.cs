extern alias WilcoWeb;

using GaugeChart = WilcoWeb::Wilco.Shared.Components.Charts.GaugeChart;

namespace Wilco.Api.Tests.Web;

/// <summary>Dashboard gauge: the text under the figure fits inside the ring (rule: never any cut text).</summary>
[TestFixture]
public sealed class GaugeChartTests
{
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("24 cœurs", null)]
    [TestCase("tous en ligne", null)]
    [TestCase("nœud hors ligne", null)]
    [TestCase("37,6 Go / 46,9 Go", 70)]
    [TestCase("222,2 Go / 420,6 Go", 70)]
    public void SubLength_WhenTheTextIsLongerThanTheRing_ShouldTightenIt(string? sub, int? expected) =>
        Assert.That(GaugeChart.SubLength(sub), Is.EqualTo(expected));
}
