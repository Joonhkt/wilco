using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Corbeille;

/// <summary>Recycle bin on a phone (390 px): each line becomes a card, without horizontal scrolling, buttons visible and clickable.</summary>
[TestFixture]
public sealed class CorbeilleTelephoneTests : Support.E2EPageTest
{
    private static readonly HttpClient _Http = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/") };

    [Test]
    public async Task Corbeille_WhenOpenedOnAPhone_ShouldShowEachRowAsACardWithItsActionsAndNoHorizontalScroll()
    {
        var name = "dj-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await _Http.PostAsJsonAsync("api/walls", new { name, title = "Mur " + name, refreshSeconds = (int?)null, forceDark = false, blocks = new[] { new { kind = "RunningVms", x = 0, y = 0, w = 4, h = 2, page = 0 } } });
        created.EnsureSuccessStatusCode();
        using var deleted = await _Http.DeleteAsync("api/walls/" + name);
        deleted.EnsureSuccessStatusCode();
        await Page.SetViewportSizeAsync(390, 844);
        await GotoAsync("/trash");

        var row = Page.Locator(".trash-table tbody tr", new() { HasText = name }).First;
        await Expect(row).ToBeVisibleAsync();
        var overflow = await Page.EvaluateAsync<double[]>("() => [document.documentElement.scrollWidth, document.documentElement.clientWidth, document.querySelector('.table-responsive').scrollWidth, document.querySelector('.table-responsive').clientWidth]");
        Assert.Multiple(() =>
        {
            Assert.That(overflow[0], Is.LessThanOrEqualTo(overflow[1] + 1), "la page défile en largeur");
            Assert.That(overflow[2], Is.LessThanOrEqualTo(overflow[3] + 1), "le tableau défile en largeur");
        });
        Assert.That(await row.EvaluateAsync<string>("e => getComputedStyle(e).display"), Is.EqualTo("block"), "ligne en carte");
        var restore = row.GetByRole(AriaRole.Button, new() { Name = "Restaurer" });
        var erase = row.GetByRole(AriaRole.Button, new() { Name = "Effacer" });
        await Expect(restore).ToBeInViewportAsync();
        await Expect(erase).ToBeInViewportAsync();
        Assert.That(await row.EvaluateAsync<string>("e => getComputedStyle(e.querySelectorAll('td')[2], '::before').content"), Is.EqualTo("\"Supprimé par\""), "libellé de la colonne dans la carte");
        var shots = Path.Combine(TestContext.CurrentContext.WorkDirectory, "e2e-captures");
        Directory.CreateDirectory(shots);
        await Page.ScreenshotAsync(new() { Path = Path.Combine(shots, "corbeille-390.png") });

        // Clickable: "Restore" gives back the wall and removes the line.
        await restore.ClickAsync();
        await Expect(Page.Locator(".trash-table tbody tr", new() { HasText = name })).ToHaveCountAsync(0);
        await _Http.DeleteAsync("api/walls/" + name);
        await PurgeAsync(name);
    }

    /// <summary>Erases the test leftovers from the recycle bin (the deleted wall stays there thirty days).</summary>
    private static async Task PurgeAsync(string name)
    {
        var items = await _Http.GetFromJsonAsync<System.Text.Json.JsonElement>("api/trash");
        foreach (var item in items.GetProperty("data").EnumerateArray().Where(i => i.GetProperty("name").GetString() == name))
            await _Http.DeleteAsync("api/trash/" + item.GetProperty("id").GetInt64());
    }

    [Test]
    public async Task Corbeille_WhenOpenedOnADesktop_ShouldKeepTheTable()
    {
        var name = "dj-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await _Http.PostAsJsonAsync("api/walls", new { name, title = "Mur " + name, refreshSeconds = (int?)null, forceDark = false, blocks = new[] { new { kind = "RunningVms", x = 0, y = 0, w = 4, h = 2, page = 0 } } });
        created.EnsureSuccessStatusCode();
        await _Http.DeleteAsync("api/walls/" + name);
        await Page.SetViewportSizeAsync(1400, 900);
        await GotoAsync("/trash");

        var row = Page.Locator(".trash-table tbody tr", new() { HasText = name }).First;
        await Expect(row).ToBeVisibleAsync();
        Assert.That(await row.EvaluateAsync<string>("e => getComputedStyle(e).display"), Is.EqualTo("table-row"));
        await Expect(Page.Locator(".trash-table thead th").First).ToBeVisibleAsync();
        await PurgeAsync(name);
    }
}
