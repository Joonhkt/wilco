using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Datacenters;

/// <summary>Infrastructure, page of a node and "Remove a node", read only on the local stack (nothing is saved).</summary>
[TestFixture]
public sealed class DatacentersEtNoeudTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task Infrastructure_WhenNewDatacenterOpenedThenEscaped_ShouldShowTheFormAndCloseWithoutSaving()
    {
        var (_, name) = await FirstDatacenterAsync();
        await GotoAsync("/infrastructure");
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true })).ToBeVisibleAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau datacenter" }).First, dialog);
        await Expect(dialog.GetByLabel("Nom", new() { Exact = true })).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task NodeSheet_WhenHardwareTabClicked_ShouldShowTheNodeAndOpenTheTab()
    {
        var (id, _) = await FirstDatacenterAsync();
        await GotoAsync($"/datacenters/{id}/nodes/pve-node-01");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "pve-node-01" })).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Matériel", Exact = true }).ClickAsync();

        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("tab=hardware"));
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task RemoveNode_WhenOpened_ShouldShowTheFirstStep()
    {
        await GotoAsync("/tools/remove-node");

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Retirer un nœud du cluster" })).ToBeVisibleAsync();
        // A single datacenter: it is chosen automatically (DatacenterPicker), no more "Choose a datacenter."; several: to be chosen.
        var count = (await _Http.GetFromJsonAsync<JsonElement>("datacenters")).GetProperty("data").GetArrayLength();
        if (count == 1)
            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("[?&]dc="));
        else
            await Expect(Page.GetByText("Choisissez un datacenter.")).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    private async Task<(string Id, string Name)> FirstDatacenterAsync()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var first = body.GetProperty("data")[0];
        return (first.GetProperty("id").GetString()!, first.GetProperty("name").GetString()!);
    }
}
