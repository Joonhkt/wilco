using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Datacenters;

/// <summary>"Silence notifications" of a datacenter: the "Let critical events through" box (checked by default) follows the silence. Restored at the end.</summary>
[TestFixture]
public sealed class NotificationSilenceTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task Silence_WhenTheCriticalBoxIsCheckedOrNot_ShouldStoreItWithTheSilenceAndShowIt()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        var id = body.GetProperty("data")[0].GetProperty("id").GetString()!;
        var url = $"datacenters/{id}/notifications-silence";
        try
        {
            await GotoAsync($"/datacenters/{id}");
            var more = Page.GetByRole(AriaRole.Button, new() { Name = "Autres actions" }).First;
            var box = Page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "Laisser passer les critiques" });
            await ClickUntilVisibleAsync(more, box);
            await Expect(box).ToHaveAttributeAsync("aria-checked", "true");

            await box.ClickAsync();
            await Expect(box).ToHaveAttributeAsync("aria-checked", "false");
            await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Couper les notifications 1 h" }).ClickAsync();
            var banner = Page.Locator(".dhd-silence");
            await Expect(banner).ToBeVisibleAsync();
            await Expect(banner).Not.ToContainTextAsync("sauf les critiques");
            var off = (await _Http.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
            Assert.That(off.GetProperty("allowCritical").GetBoolean(), Is.False, "case décochée : tout est coupé");

            await banner.GetByRole(AriaRole.Button, new() { Name = "Rétablir" }).ClickAsync();
            await Expect(banner).ToBeHiddenAsync();

            await ClickUntilVisibleAsync(more, box);
            await Expect(box).ToHaveAttributeAsync("aria-checked", "false", new() { Timeout = 2000 }); // choice kept in the page
            await box.ClickAsync();
            await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Couper les notifications 1 h" }).ClickAsync();
            await Expect(banner).ToContainTextAsync("sauf les critiques");
            var on = (await _Http.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
            Assert.That(on.GetProperty("allowCritical").GetBoolean(), Is.True, "case cochée : les critiques passent");
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await _Http.DeleteAsync(url); // nothing stays silenced
        }
    }
}
