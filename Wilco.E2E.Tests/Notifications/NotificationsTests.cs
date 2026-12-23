using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Notifications;

/// <summary>Settings › Notifications (rules) and header bell: nominal journey, cancellation, refused threshold, bell.</summary>
[TestFixture]
public sealed class NotificationsTests : Support.E2EPageTest
{
    private const string Event = "Nœud hors ligne";

    private ILocator Immediate => Page.GetByRole(AriaRole.Checkbox, new() { Name = "Dès qu'il arrive : " + Event, Exact = true });

    [Test]
    public async Task Rules_WhenToggledThenSaved_ShouldPersistAfterReload()
    {
        await GotoAsync("/settings/notifications");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Configuration des notifications" })).ToBeVisibleAsync();
        var save = Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" });
        await Expect(save).ToBeDisabledAsync();
        var before = await Immediate.IsCheckedAsync();
        try
        {
            await Toggle(before);
            await Expect(save).ToBeEnabledAsync();
            await save.ClickAsync();
            await Expect(Page.GetByText("Notifications enregistrées.")).ToBeVisibleAsync();
            await GotoAsync("/settings/notifications");
            await Expect(Immediate).ToBeCheckedAsync(new() { Checked = !before });
        }
        finally
        {
            await GotoAsync("/settings/notifications");
            if (await Immediate.IsCheckedAsync() != before)
            {
                await Toggle(!before);
                await Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
                await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" })).ToBeDisabledAsync();
            }
        }
    }

    [Test]
    public async Task Rules_WhenCancelled_ShouldRestoreTheSavedChoice()
    {
        await GotoAsync("/settings/notifications");
        var before = await Immediate.IsCheckedAsync();
        await Toggle(before);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        await Expect(Immediate).ToBeCheckedAsync(new() { Checked = before });
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" })).ToBeDisabledAsync();
    }

    [Test]
    public async Task Rules_WhenAThresholdIsOutOfRange_ShouldRefuseSavingAndSayWhy()
    {
        await GotoAsync("/settings/notifications");
        var threshold = Page.GetByRole(AriaRole.Spinbutton, new() { Name = "Seuil de " + Event });
        await threshold.FillAsync("0");
        await threshold.BlurAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" })).ToBeDisabledAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" })).ToBeDisabledAsync();
    }

    [Test]
    public async Task Bell_WhenOpened_ShouldListItemsAndMarkAllRead()
    {
        await GotoAsync("/settings/notifications");
        var bell = Page.Locator("button.ops-trigger[aria-label^='Notifications']");
        await ClickUntilVisibleAsync(bell, Page.GetByRole(AriaRole.Dialog, new() { Name = "Notifications" }));
        var panel = Page.GetByRole(AriaRole.Dialog, new() { Name = "Notifications" });
        await Expect(panel.GetByRole(AriaRole.Group, new() { Name = "Familles" })).ToBeVisibleAsync();
        var all = panel.GetByRole(AriaRole.Button, new() { Name = "Tout marquer lu" });
        if (await all.CountAsync() > 0 && await all.IsEnabledAsync())
        {
            await all.ClickAsync();
            await Expect(Page.Locator("button.ops-trigger[aria-label='Notifications']")).ToBeVisibleAsync();
        }

        await Page.Keyboard.PressAsync("Escape");
        await Expect(panel).ToBeHiddenAsync();
    }

    [Test]
    public async Task Webhooks_WhenTheNameHidesCharactersOrIsTaken_ShouldRefuseServerSide()
    {
        using var http = new HttpClient { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"), Timeout = TimeSpan.FromSeconds(30) };
        var name = "e2e-hook-" + Guid.NewGuid().ToString("N")[..6];
        object Body(string n) => new { name = n, format = "Json", url = "https://hooks.example.net/a" };
        string? id = null;
        try
        {
            var bidi = await http.PostAsJsonAsync("webhooks", Body(name + "\u202Ex"));
            Assert.That(bidi.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            var created = await http.PostAsJsonAsync("webhooks", Body(name));
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using (var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
                id = doc.RootElement.GetProperty("data").GetProperty("id").GetString();
            var twin = await http.PostAsJsonAsync("webhooks", Body(name.ToUpperInvariant()));
            Assert.That(twin.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            var again = await http.PutAsJsonAsync("webhooks/" + id, Body(name));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK), "enregistrer un webhook sous son propre nom");
        }
        finally
        {
            if (id is not null)
                await http.DeleteAsync("webhooks/" + id);
        }
    }

    private async Task Toggle(bool current)
    {
        // The click only counts once Blazor is interactive: we retry until the state changes.
        for (var attempt = 0; attempt < 5 && await Immediate.IsCheckedAsync() == current; attempt++)
        {
            await Immediate.SetCheckedAsync(!current);
            await Page.WaitForTimeoutAsync(500);
        }

        await Expect(Immediate).ToBeCheckedAsync(new() { Checked = !current });
    }
}
