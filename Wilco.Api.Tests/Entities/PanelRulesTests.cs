using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"See all" panel and reading of the real space on the VM page.</summary>
[TestFixture]
public sealed class PanelRulesTests
{
    [Test]
    public void ShouldFocus_WhenPanelStaysOpenAcrossRefresh_ShouldNotStealFocus()
    {
        Assert.That(PanelRules.ShouldFocus(wasOpen: true, open: true), Is.False);
    }

    [Test]
    public void ShouldFocus_WhenPanelJustOpened_ShouldFocus()
    {
        Assert.That(PanelRules.ShouldFocus(wasOpen: false, open: true), Is.True);
        Assert.That(PanelRules.ShouldFocus(wasOpen: false, open: false), Is.False);
    }

    [Test]
    public void KeepOpen_WhenVolumesDisappear_ShouldClosePanelSoItDoesNotReopenAlone()
    {
        Assert.That(PanelRules.KeepOpen(open: true, rows: 0), Is.False);
        Assert.That(PanelRules.KeepOpen(open: true, rows: 5), Is.True);
        Assert.That(PanelRules.KeepOpen(open: false, rows: 5), Is.False);
    }

    [Test]
    public void NeedsRead_WhenSheetIsRefreshedWithSameKey_ShouldReadAgain()
    {
        var first = new object();

        Assert.That(PanelRules.NeedsRead("dc/1/True", "dc/1/True", first, first), Is.False);
        Assert.That(PanelRules.NeedsRead("dc/1/True", "dc/1/True", first, new object()), Is.True);
        Assert.That(PanelRules.NeedsRead("dc/1/True", "dc/2/True", first, first), Is.True);
        Assert.That(PanelRules.NeedsRead(null, "dc/1/True", null, null), Is.True);
    }
}
