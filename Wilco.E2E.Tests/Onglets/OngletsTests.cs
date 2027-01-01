using Wilco.E2E.Tests.Support;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Onglets;

/// <summary>
///     Every tab of every detail page, opened by a click, from the first tab then one after the other: the tab clicked becomes the active one
///     and the page stays up (no error bar, no console error). A tab that breaks its page is named.
/// </summary>
[TestFixture]
public sealed class OngletsTests : E2EPageTest
{
    /// <summary>Tabs of a detail page (DetailTabs: buttons or links) or of a page with its own bar; Ceph and SDN: their bar, not the datacenter's above.</summary>
    private string _Tabs = "";

    [TestCase("vm", 6)]
    [TestCase("vm-services", 7)]
    [TestCase("container", 4)]
    [TestCase("node", 8)]
    [TestCase("datacenter", 8)]
    [TestCase("client", 6)]
    [TestCase("pbs", 5)]
    [TestCase("ceph", 5)]
    [TestCase("sdn", 3)]
    [TestCase("backup-planner", 2)]
    [TestCase("rights", 3)]
    [TestCase("integrations", 3)]
    [TestCase("docker", 2)]
    public async Task Tab_WhenEachOneIsOpened_ShouldShowWithoutBreakingThePage(string page, int atLeast)
    {
        var address = await AddressAsync(page);
        _Tabs = page is "ceph" or "sdn" ? $".{page}-tab:visible" : ".sheet-tab:visible, main [role=tab]:not(.sheet-tab):visible";
        // Wide screen: no tab is folded into "⋯", each keeps its place in the bar.
        await Page.SetViewportSizeAsync(2200, 1000);
        var labels = await LabelsAsync(address, atLeast);
        List<string> broken = [];

        for (var i = 1; i < labels.Length; i++)
        {
            // Each tab from the first one, on a page just opened: a page already broken by the previous tab proves nothing.
            await LabelsAsync(address, atLeast);
            await OpenAsync(i, labels[i], broken);
        }

        await LabelsAsync(address, atLeast);
        for (var i = 1; i <= labels.Length; i++)
            if (!await OpenAsync(i % labels.Length, labels[i % labels.Length], broken))
                break;

        Assert.Multiple(() =>
        {
            Assert.That(broken, Is.Empty);
            Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
        });
    }

    private async Task<string[]> LabelsAsync(string address, int atLeast)
    {
        await GotoAsync(address);
        await Expect(Page.Locator(_Tabs).Nth(atLeast - 1)).ToBeVisibleAsync(new() { Timeout = 30_000 });
        // Tabs that appear with a reading (services, software) and the fit of the bar.
        await Page.WaitForTimeoutAsync(1500);
        return await Page.Locator(_Tabs).EvaluateAllAsync<string[]>("tabs => tabs.map(t => (t.getAttribute('aria-label') || t.innerText).trim().replace(/\\s+/g, ' '))");
    }

    private async Task<bool> OpenAsync(int index, string label, List<string> broken)
    {
        var tab = Page.Locator(_Tabs).Nth(index);
        try
        {
            await tab.ClickAsync(new() { Timeout = 15_000 });
            await Expect(tab.Or(Page.Locator("#blazor-error-ui")).And(Page.Locator("[aria-selected=true], [aria-current=page], #blazor-error-ui:visible")).First)
                .ToBeVisibleAsync(new() { Timeout = 15_000 });
            // The tab reads its data once shown: it can still break the page then.
            await Page.WaitForTimeoutAsync(700);
        }
        catch (Exception ex) when (ex is TimeoutException or Microsoft.Playwright.PlaywrightException)
        {
            broken.Add($"{label} : pas devenu l'onglet actif");
            return false;
        }

        if (!await Page.Locator("#blazor-error-ui").IsVisibleAsync())
            return true;
        broken.Add($"{label} : page plantée");
        return false;
    }

    private static async Task<string> AddressAsync(string page)
    {
        var main = await StackApi.MainAsync();
        return page switch
        {
            "vm" => $"/datacenters/{main.Id}/vms/101",
            "vm-services" => $"/datacenters/{(await StackApi.SecondAsync()).Id}/vms/{StackApi.SecondVmId}",
            "container" => $"/datacenters/{main.Id}/vms/201",
            "node" => $"/datacenters/{main.Id}/nodes/{(await StackApi.DataAsync($"datacenters/{main.Id}/maintenance"))[0].GetProperty("node").GetString()}",
            "datacenter" => $"/datacenters/{main.Id}",
            "client" => $"/clients/{await StackApi.ClientAsync()}",
            "pbs" => $"/pbs/{(await StackApi.DataAsync("pbs"))[0].GetProperty("id").GetString()}",
            "ceph" => $"/datacenters/{main.Id}/ceph",
            "sdn" => $"/datacenters/{main.Id}/sdn",
            "backup-planner" => "/tools/backup-planner",
            _ => "/" + page
        };
    }
}
