namespace Wilco.Api.Tests.Entities;

/// <summary>"Capacity" reading of the dashboard: each graphic element carries its detail tooltip (no Blazor rendering in tests: the sources are read).</summary>
[TestFixture]
public sealed class CapacityChartTipTests
{
    [TestCase("RamWaterfallWidget.razor", "wf-step ctip")]
    [TestCase("ThresholdsWidget.razor", "th-row ctip")]
    [TestCase("RamTrendWidget.razor", "rt-hit ctip")]
    [TestCase("CpuSizingWidget.razor", "<a class=\"ctip\"")]
    public void CapacityWidgets_WhenHovered_ShouldCarryTheDetailTipNotANativeTitle(string widget, string tipped)
    {
        var razor = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Widgets", widget));
        Assert.Multiple(() =>
        {
            Assert.That(razor, Does.Contain(tipped).And.Contain("ChartTip.Attrs("));
            Assert.That(razor, Does.Not.Contain(" title=\"").And.Not.Contain("<title>"), "une seule bulle, pas de title natif en double");
        });
    }

    [Test]
    public void ChartTip_WhenFocusedByKeyboard_ShouldShowTheSharedMouseTip()
    {
        var script = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "js", "hover-menus.js"));
        var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("document.addEventListener('focusin'").And.Contain("closest('[data-tip]')"), "la bulle commune se montre aussi au focus");
            Assert.That(css, Does.Contain(".mouse-tip {").And.Contain("pointer-events: none;"), "la bulle ne prend pas le clic");
            Assert.That(css, Does.Contain(".ctip:focus-visible"));
        });
    }
}
