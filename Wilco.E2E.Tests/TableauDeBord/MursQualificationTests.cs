using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.TableauDeBord;

/// <summary>
///     Qualification U13: two people on the same wall (the second one is refused, not overwritten, and reloads), live detail window
///     reached and closed with the keyboard, "Paused" badge when the picture is frozen.
/// </summary>
[TestFixture]
public sealed class MursQualificationTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new() { BaseAddress = new Uri("http://localhost:5078/") };

    [Test]
    public async Task Mur_WhenTwoPeopleSaveTheSameWall_ShouldRefuseTheSecondAndOfferToReload()
    {
        var name = "q13-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await _Http.PostAsJsonAsync("api/walls", new { name, title = "Mur " + name, refreshSeconds = (int?)null, forceDark = true, blocks = new[] { new { kind = "RunningVms", x = 0, y = 0, w = 4, h = 3, page = 0 } } });
        created.EnsureSuccessStatusCode();
        try
        {
            var other = await Page.Context.NewPageAsync();
            await GotoAsync("/reports/walls/" + name);
            await Expect(Page.GetByLabel("Titre du mur")).ToHaveValueAsync("Mur " + name);
            await other.GotoAsync(BaseUrl + "/reports/walls/" + name);
            await Expect(other.GetByLabel("Titre du mur")).ToHaveValueAsync("Mur " + name);

            // First person: saves.
            await ChangeTitleAsync(Page, "Titre A");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
            await Expect(Page.GetByText("Mur enregistré.")).ToBeVisibleAsync();

            // Second person, on the previous reading: refused with the reason and "Reload".
            await ChangeTitleAsync(other, "Titre B");
            await other.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
            await Expect(other.GetByText("modifié par quelqu'un d'autre").First).ToBeVisibleAsync();
            var wall = await _Http.GetFromJsonAsync<System.Text.Json.JsonElement>("api/walls/" + name);
            Assert.That(wall.GetProperty("data").GetProperty("title").GetString(), Is.EqualTo("Titre A"), "rien n'a été écrasé");

            await other.GetByRole(AriaRole.Button, new() { Name = "Recharger" }).ClickAsync();
            await Expect(other.GetByLabel("Titre du mur")).ToHaveValueAsync("Titre A");
            await ChangeTitleAsync(other, "Titre B");
            await other.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
            await Expect(other.GetByText("Mur enregistré.")).ToBeVisibleAsync();
        }
        finally
        {
            await _Http.DeleteAsync("api/walls/" + name);
        }
    }

    [Test]
    public async Task Accueil_WhenTheLiveCurveIsFocused_ShouldOpenItsDetailOnEnterAndCloseOnEscape()
    {
        await GotoAsync("/");
        var curve = Page.Locator(".live-open").First;
        await Expect(curve).ToBeVisibleAsync(new() { Timeout = 30000 });
        Assert.That(await curve.GetAttributeAsync("tabindex"), Is.EqualTo("0"), "la courbe se prend au Tab");
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await OpenByKeyAsync(curve, dialog);
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
    }

    [Test]
    public async Task Accueil_WhenSpaceIsPressedOnTheLiveCurve_ShouldNotScrollThePage()
    {
        await GotoAsync("/");
        var curve = Page.Locator(".live-open").First;
        await Expect(curve).ToBeVisibleAsync(new() { Timeout = 30000 });
        // Last listener of the window: it sees whether Space was stopped before (otherwise the browser scrolls the page).
        await Page.EvaluateAsync("window.__spacePrevented = null; window.addEventListener('keydown', e => { if (e.key === ' ') window.__spacePrevented = e.defaultPrevented; });");
        await curve.FocusAsync();

        await Page.Keyboard.PressAsync(" ");

        Assert.That(await Page.EvaluateAsync<bool?>("window.__spacePrevented"), Is.True, "Espace sur la courbe n'est pas laissé au défilement de la page");
        Assert.That(await Page.EvaluateAsync<double>("window.scrollY"), Is.Zero);
    }

    [Test]
    public async Task Accueil_WhenTheDetailIsPaused_ShouldSayEnPauseInsteadOfEnDirect()
    {
        await GotoAsync("/");
        var curve = Page.Locator(".live-open").First;
        await Expect(curve).ToBeVisibleAsync(new() { Timeout = 30000 });
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await OpenByKeyAsync(curve, dialog);
        await Expect(dialog.Locator(".live-badge")).ToContainTextAsync("En direct");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Pause" }).ClickAsync();
        await Expect(dialog.Locator(".live-badge")).ToContainTextAsync("En pause");
        await Expect(dialog.Locator(".live-badge")).Not.ToContainTextAsync("En direct");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Reprendre" }).ClickAsync();
        await Expect(dialog.Locator(".live-badge")).ToContainTextAsync("En direct");
    }

    /// <summary>Changes the title until "Save" lights up (before Blazor is interactive, the input is lost).</summary>
    private static async Task ChangeTitleAsync(IPage page, string title)
    {
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" });
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await page.GetByLabel("Titre du mur").FillAsync(title);
            await page.GetByLabel("Titre du mur").BlurAsync();
            try
            {
                await Expect(save).ToBeEnabledAsync(new() { Timeout = 1500 });
                return;
            }
            catch (PlaywrightException)
            {
            }
        }

        await Expect(save).ToBeEnabledAsync();
    }

    /// <summary>Enter on the curve; retried as long as Blazor is not interactive.</summary>
    private static async Task OpenByKeyAsync(ILocator curve, ILocator dialog)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await curve.FocusAsync();
            await curve.PressAsync("Enter");
            try
            {
                await dialog.WaitForAsync(new() { Timeout = 2000 });
                return;
            }
            catch (TimeoutException)
            {
            }
        }

        await Expect(dialog).ToBeVisibleAsync();
    }
}
