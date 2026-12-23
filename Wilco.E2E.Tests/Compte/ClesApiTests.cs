using System.Net;
using System.Net.Http.Headers;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Compte;

/// <summary>My account › API/MCP keys: create (secret shown only once), revoke (refused from the next call), name refused.</summary>
[TestFixture]
public sealed class ClesApiTests : Support.E2EPageTest
{
    private static readonly string _Api = (Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/";

    [Test]
    public async Task Key_WhenCreatedThenRevoked_ShouldShowTheSecretOnceAndRefuseItAfter()
    {
        var name = "e2e-cle-" + Guid.NewGuid().ToString("N")[..6];
        await GotoAsync("/account#jetons");
        var block = Page.GetByRole(AriaRole.Region, new() { Name = "Clés API/MCP" });
        await block.GetByLabel("Nom", new() { Exact = true }).FillAsync(name);
        await block.GetByRole(AriaRole.Button, new() { Name = "Créer", Exact = true }).ClickAsync();

        var shown = block.GetByRole(AriaRole.Status).Locator("code").First;
        await Expect(shown).ToContainTextAsync("wlc_");
        var secret = (await shown.TextContentAsync())!.Trim();
        Assert.That(await CallAsync(secret), Is.EqualTo(HttpStatusCode.OK));

        // Never displayed again after a page reload.
        await Page.ReloadAsync();
        var item = block.Locator("li.tokens-item", new() { HasText = name });
        await Expect(item).ToBeVisibleAsync();
        Assert.That(await Page.ContentAsync(), Does.Not.Contain(secret));

        await item.GetByRole(AriaRole.Button, new() { Name = "Révoquer" }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Révoquer" }).ClickAsync();
        await Expect(item).ToBeHiddenAsync();
        Assert.That(await CallAsync(secret), Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    // A formatting character (reversed writing direction) would disguise the name in the administrators' list and the audit.
    [Test]
    public async Task Name_WhenItHoldsAFormatCharacter_ShouldSayWhyAndKeepCreateDisabled()
    {
        await GotoAsync("/account#jetons");
        var block = Page.GetByRole(AriaRole.Region, new() { Name = "Clés API/MCP" });

        await block.GetByLabel("Nom", new() { Exact = true }).FillAsync("cle‮envers");

        await Expect(block.GetByRole(AriaRole.Alert)).ToContainTextAsync("sans caractère de contrôle");
        await Expect(block.GetByRole(AriaRole.Button, new() { Name = "Créer", Exact = true })).ToBeDisabledAsync();
    }

    private static async Task<HttpStatusCode> CallAsync(string secret)
    {
        using var http = new HttpClient { BaseAddress = new Uri(_Api), Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "datacenters");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }
}
