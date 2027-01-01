using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Inventaire;

/// <summary>
///     Inventory (local stack, fake Proxmox with two datacenters): the list figures follow the filters, the search does not break
///     on strange text, and a bulk action on VMs of two datacenters opens in a single window, one card per datacenter.
/// </summary>
[TestFixture]
public sealed class InventaireTests : Support.E2EPageTest
{
    private ILocator Rows => Page.Locator("tbody tr");

    private async Task OpenAsync()
    {
        await GotoAsync("/inventory");
        await Expect(Rows.Nth(3)).ToBeVisibleAsync();
    }

    private static async Task DisarmAllAsync()
    {
        using var http = new HttpClient { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/") };
        using var doc = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("datacenters"));
        foreach (var id in doc.RootElement.GetProperty("data").EnumerateArray().Select(d => d.GetProperty("id").GetString()))
            (await http.DeleteAsync($"datacenters/{id}/arming")).EnsureSuccessStatusCode();
    }

    [Test]
    public async Task StatusFilter_WhenStoppedIsChecked_ShouldListAsManyRowsAsTheStoppedTile()
    {
        await OpenAsync();
        var all = await Rows.CountAsync();
        var status = Page.Locator("button[aria-label=Statut]:visible").First;
        await ClickUntilVisibleAsync(status, Page.GetByText("Arrêtées", new() { Exact = true }).Last);
        await Page.GetByText("Arrêtées", new() { Exact = true }).Last.ClickAsync();

        await Expect(Rows).Not.ToHaveCountAsync(all);
        var stopped = await Rows.CountAsync();
        Assert.That(stopped, Is.GreaterThan(0).And.LessThan(all));
        await Expect(Page.Locator(".inv-tiles").GetByText(stopped.ToString(System.Globalization.CultureInfo.InvariantCulture), new() { Exact = true }).First).ToBeVisibleAsync();
    }

    /// <summary>
    ///     The "VM" badge and the total tile count the same VMs, once the lazy readings have arrived (the lines of deleted
    ///     VMs, when there are some, are not VMs: code guard in ScreenFixesMarkupTests).
    /// </summary>
    [Test]
    public async Task KindChip_WhenTheListHasLoaded_ShouldCountTheSameVmsAsTheTotalTile()
    {
        await OpenAsync();
        await Page.WaitForTimeoutAsync(2500);

        var tile = await Page.Locator(".inv-tiles .inv-total-part[aria-label$=VM]").First.GetAttributeAsync("aria-label");
        await Expect(Page.Locator("button[aria-label^='VM ']").First).ToHaveAttributeAsync("aria-label", $"VM {tile!.Split(' ')[0]}");
    }

    [TestCase("%'\"<script>")]
    [TestCase("zzz-introuvable")]
    public async Task Search_WhenNothingMatches_ShouldSayItInOneRowAndKeepTheTextAsTyped(string typed)
    {
        await OpenAsync();
        var search = Page.Locator("input.search-input").First;
        await search.FillAsync(typed);

        await Expect(Rows).ToHaveCountAsync(1);
        await Expect(Rows.First).ToContainTextAsync("Rien ne correspond");
        await Expect(search).ToHaveValueAsync(typed);
    }

    [Test]
    public async Task BulkReboot_WhenGuestsOfTwoDatacentersAreChecked_ShouldOpenOneWindowWithOneCardPerDatacenter()
    {
        await DisarmAllAsync();
        var (main, second) = (await Support.StackApi.MainAsync(), await Support.StackApi.SecondAsync());
        await OpenAsync();
        await Page.GetByLabel($"Sélectionner {await Support.StackApi.VmNameAsync(main, 101)}", new() { Exact = true }).First.CheckAsync();
        await Page.GetByLabel($"Sélectionner {await Support.StackApi.VmNameAsync(second, Support.StackApi.SecondVmId)}", new() { Exact = true }).First.CheckAsync();

        var reboot = Page.GetByRole(AriaRole.Button, new() { Name = "Redémarrer", Exact = true }).Last;
        await reboot.ClickAsync();

        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog).ToHaveCountAsync(1);
        await Expect(dialog).ToContainTextAsync("Redémarrer 2 VM");
        await Expect(dialog.GetByText("1 VM", new() { Exact = true })).ToHaveCountAsync(2);
        // One card per targeted datacenter, each with its "Arm" button (none is armed at the start: the test disarms them).
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Armer" })).ToHaveCountAsync(2);
    }
}
