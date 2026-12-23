using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Ceph;

/// <summary>Ceph page of a datacenter, read only on the local stack (nothing is modified).</summary>
[TestFixture]
public sealed class CephPageTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task CephPage_WhenOpenedThenEachTabClicked_ShouldShowTheTabWithoutConsoleError()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var id = body.GetProperty("data")[0].GetProperty("id").GetString()!;
        await GotoAsync($"/datacenters/{id}/ceph");
        var tabs = Page.Locator("button.ceph-tab");
        await Expect(tabs.First).ToBeVisibleAsync(new() { Timeout = 30000 });
        var count = await tabs.CountAsync();
        Assert.That(count, Is.GreaterThanOrEqualTo(3), "onglets Ceph");
        var shown = 0;
        await Page.ScreenshotAsync(new() { Path = Environment.GetEnvironmentVariable("WILCO_E2E_SHOTS") is { } dir ? Path.Combine(dir, "ceph-0.png") : "ceph-0.png", FullPage = true });
        for (var i = 0; i < count; i++)
        {
            var tab = tabs.Nth(i);
            if (!await tab.IsVisibleAsync())
                continue; // folded into the "…" menu of the tab bar
            await tab.ClickAsync();
            await Expect(tab).ToHaveAttributeAsync("aria-selected", "true");
            shown++;
        }

        Assert.That(shown, Is.GreaterThanOrEqualTo(3), "onglets visibles cliqués");
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task PoolsTab_WhenOpened_ShouldKeepTheAutoscalerChoiceOnOneLine()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var id = body.GetProperty("data")[0].GetProperty("id").GetString()!;
        await GotoAsync($"/datacenters/{id}/ceph");
        var tab = Page.Locator("button.ceph-tab[aria-label=\"Pools\"]");
        await tab.WaitForAsync();
        await tab.ClickAsync();
        var choice = Page.Locator(".ceph-pools .select-btn").First;
        await Expect(choice).ToBeVisibleAsync();
        var box = await choice.BoundingBoxAsync();
        Assert.That(box, Is.Not.Null);
        Assert.That(box!.Height, Is.LessThan(60), "le choix de l'autoscaler tient sur une ligne (hauteur " + box.Height + ")");
        Assert.That(box.Width, Is.GreaterThan(80), "le choix de l'autoscaler n'est pas écrasé (largeur " + box.Width + ")");
    }

    [Test]
    public async Task PoolCreateDialog_WhenOnlyOneCopyIsChosen_ShouldWarnWithoutBlockingTheForm()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var id = body.GetProperty("data")[0].GetProperty("id").GetString()!;
        await GotoAsync($"/datacenters/{id}/ceph");
        var tab = Page.Locator("button.ceph-tab[aria-label=\"Pools\"]");
        await tab.WaitForAsync();
        await tab.ClickAsync();
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau pool", Exact = true }), Page.GetByLabel("Nom du pool"));
        var warning = Page.GetByText("Une seule copie : un disque perdu = données perdues.");
        await Expect(warning).ToHaveCountAsync(0);

        var fewer = Page.GetByRole(AriaRole.Button, new() { Name = "Une copie de moins" });
        for (var i = 0; i < 2 && await fewer.IsEnabledAsync(); i++)
            await fewer.ClickAsync();

        await Expect(warning).ToBeVisibleAsync();
        await Expect(Page.Locator(".cpc .is-invalid")).ToHaveCountAsync(0);
    }
}
