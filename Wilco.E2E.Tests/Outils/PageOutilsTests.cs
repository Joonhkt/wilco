using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Outils;

/// <summary>Tools page: the catalog tiles are shown in full (never a name cut by "…"), at 1400 and 1920 px, in light and dark.</summary>
[TestFixture]
public sealed class PageOutilsTests : Support.E2EPageTest
{
    [TestCase(1400, false)]
    [TestCase(1920, false)]
    [TestCase(1920, true)]
    public async Task Tiles_WhenShown_ShouldNeverCutAName(int width, bool dark)
    {
        await Page.SetViewportSizeAsync(width, 1000);
        await Page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
        await GotoAsync("/tools");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Outils", Level = 1 })).ToBeVisibleAsync(new() { Timeout = 30000 });
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Libérer la RAM des hôtes" }).First).ToBeVisibleAsync();

        if (dark && width == 1920)
            await Page.ScreenshotAsync(new() { Path = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "outils-1920-sombre.png") });
        var cut = await Page.EvaluateAsync<string[]>(@"() => [...document.querySelectorAll('main *')]
            .filter(e => getComputedStyle(e).textOverflow === 'ellipsis' && e.scrollWidth > e.clientWidth + 1)
            .map(e => e.textContent.trim().slice(0, 60))");

        Assert.That(cut, Is.Empty, "textes coupés par une ellipse");
    }

    [Test]
    public async Task Tile_WhenClicked_ShouldOpenTheRamReclaimDialogWithItsAnalysis()
    {
        await GotoAsync("/tools");
        var tile = Page.GetByRole(AriaRole.Button, new() { Name = "Libérer la RAM des hôtes" }).First;
        await tile.ClickAsync();

        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = "Libérer la RAM des hôtes" })).ToBeVisibleAsync();
        // Several datacenters: nothing is chosen automatically, the analysis waits for the choice (only one: chosen automatically).
        var datacenter = dialog.GetByRole(AriaRole.Combobox).First;
        if ((await datacenter.InnerTextAsync()).Contains("non renseigné", StringComparison.Ordinal))
        {
            await datacenter.ClickAsync();
            await Page.GetByRole(AriaRole.Option).Filter(new() { HasNotText = "non renseigné" }).First.ClickAsync();
        }

        await Expect(dialog.GetByText("Par nœud, le plus récupérable d'abord")).ToBeVisibleAsync(new() { Timeout = 60000 });
    }
}
