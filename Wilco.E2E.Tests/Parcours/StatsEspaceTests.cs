using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>Space on a statistics block that activates with the keyboard: the page does not scroll (shared listener, data-own-space marker).</summary>
[TestFixture]
public sealed class StatsEspaceTests : ParcoursTest
{
    [TestCase("/datacenters/{0}", ".stats-entry")]
    [TestCase("/datacenters/{0}/stats", "article.stats-card")]
    public async Task StatsBlock_WhenSpaceIsPressedOnIt_ShouldNotScrollThePage(string path, string block)
    {
        var dc = (await Support.StackApi.MainAsync()).Id;
        await GotoAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, path, dc));
        var first = Page.Locator(block).First;
        await Expect(first).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Expect(first).ToHaveAttributeAsync("data-own-space", "");
        await Page.EvaluateAsync("window.__spacePrevented = null; window.addEventListener('keydown', e => { if (e.key === ' ') window.__spacePrevented = e.defaultPrevented; });");
        await first.FocusAsync();

        await Page.Keyboard.PressAsync(" ");

        Assert.That(await Page.EvaluateAsync<bool?>("window.__spacePrevented"), Is.True, "Espace ne fait pas défiler la page");
    }
}
