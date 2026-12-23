using static Microsoft.Playwright.Assertions;
using Microsoft.Playwright;

namespace Wilco.E2E.Tests.Composants;

/// <summary>Shared components: a window (dialog) has an accessible name read from its title.</summary>
[TestFixture]
public sealed class FenetresTests : Support.E2EPageTest
{
    [Test]
    public async Task Infrastructure_WhenNewDatacenterOpened_ShouldExposeADialogWithAccessibleName()
    {
        await GotoAsync("/infrastructure");
        var button = Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau datacenter" }).First;
        await Expect(button).ToBeVisibleAsync();
        var anyDialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(button, anyDialog);

        await Expect(Page.GetByRole(AriaRole.Dialog, new() { Name = "Nouveau datacenter" })).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(anyDialog).ToBeHiddenAsync();
    }

    private readonly HttpClient _Http = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"), Timeout = TimeSpan.FromSeconds(30) };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    private Task<HttpResponseMessage> SetLanguageAsync(string language) =>
        _Http.PutAsync("me/language", new StringContent($"{{\"language\":\"{language}\"}}", System.Text.Encoding.UTF8, "application/json"));

    [Test]
    public async Task Infrastructure_WhenEnglishAndInputThenEscape_ShouldShowTheEnglishHintAndANamedDialog()
    {
        using var set = await SetLanguageAsync("en");
        Assert.That(set.IsSuccessStatusCode, Is.True, "langue en : " + set.StatusCode);
        try
        {
            await GotoAsync("/infrastructure");
            var button = Page.GetByRole(AriaRole.Button, new() { Name = "New datacenter" }).First;
            await Expect(button).ToBeVisibleAsync();
            var anyDialog = Page.GetByRole(AriaRole.Dialog);
            await ClickUntilVisibleAsync(button, anyDialog);
            var named = Page.GetByRole(AriaRole.Dialog, new() { Name = "New datacenter" });
            await Expect(named).ToBeVisibleAsync();
            await named.GetByLabel("Name", new() { Exact = true }).FillAsync("x");
            await Page.Keyboard.PressAsync("Escape");
            await Expect(named.GetByRole(AriaRole.Status)).ToHaveTextAsync("Esc again to discard your input");
            await Page.Keyboard.PressAsync("Escape");
            await Expect(anyDialog).ToBeHiddenAsync();
        }
        finally
        {
            using var back = await SetLanguageAsync("fr");
        }
    }

    [Test]
    public async Task Inventory_WhenSideBySideAtVeryLargeScale_ShouldMoveTheGripWithTheArrowKeys()
    {
        using var set = await _Http.PutAsync("me/display-scale", new StringContent("{\"scale\":\"xlarge\"}", System.Text.Encoding.UTF8, "application/json"));
        Assert.That(set.IsSuccessStatusCode, Is.True, "zoom : " + set.StatusCode);
        try
        {
            await GotoAsync("/inventory");
            var grip = Page.GetByRole(AriaRole.Separator, new() { Name = "Largeur de la liste" });
            var layout = Page.GetByRole(AriaRole.Button, new() { Name = "Côte à côte" });
            await Expect(layout).ToBeVisibleAsync();
            await ClickUntilVisibleAsync(layout, Page.GetByRole(AriaRole.Button, new() { Name = "Côte à côte", Pressed = true }));
            await Page.Locator("a.inv-name").First.ClickAsync();
            await Expect(grip).ToBeVisibleAsync();
            await grip.FocusAsync();
            var start = double.Parse(await grip.GetAttributeAsync("aria-valuenow") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            await Page.Keyboard.PressAsync("ArrowRight");
            var wider = double.Parse(await grip.GetAttributeAsync("aria-valuenow") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            await Page.Keyboard.PressAsync("ArrowLeft");
            await Page.Keyboard.PressAsync("ArrowLeft");
            var narrower = double.Parse(await grip.GetAttributeAsync("aria-valuenow") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Multiple(() =>
            {
                Assert.That(wider, Is.GreaterThan(start), "flèche droite élargit la liste");
                Assert.That(narrower, Is.LessThan(wider), "flèche gauche réduit la liste");
            });
        }
        finally
        {
            using var back = await _Http.PutAsync("me/display-scale", new StringContent("{\"scale\":null}", System.Text.Encoding.UTF8, "application/json"));
        }
    }
}
