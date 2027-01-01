using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>
///     Journey 4: "Silence notifications 1 h" (critical ones allowed) from the page of a datacenter shows up in the Audit, survives the
///     reload of the page, leaves Health in place, then "Restore" clears it. The path of a critical event up to
///     the bell is not replayed here: the fake Proxmox has no live switch for an offline node (options read at startup
///     only) and the event waits for its duration (minimum 1 min) and the engine cycle; the rule (critical passes, the rest is held) is
///     covered by <c>NotificationEngineRules.IsHeldBack</c> in unit tests.
/// </summary>
[TestFixture]
public sealed class NotificationsParcoursTests : ParcoursTest
{
    [Test]
    public async Task Silence_WhenSetFromTheDatacenterSheet_ShouldShowInTheAuditSurviveAReloadAndEndWithRestore()
    {
        var main = await Support.StackApi.MainAsync();
        var (dc, person) = (main.Id, await Support.StackApi.PersonAsync());
        var url = $"datacenters/{dc}/notifications-silence";
        await Http.DeleteAsync(url);
        try
        {
            var cuts = await AuditCountAsync(dc, "NotificationSilence");
            var ends = await AuditCountAsync(dc, "NotificationSilenceEnd");

            // Page 1: the datacenters dashboard (starting point of the journey).
            await GotoAsync("/datacenters");
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Datacenters");

            // Page 2: datacenter page, 1 h silence, critical ones allowed (box checked by default).
            await GotoAsync($"/datacenters/{dc}");
            var more = Page.GetByRole(AriaRole.Button, new() { Name = "Autres actions" }).First;
            var box = Page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = "Laisser passer les critiques" });
            await ClickUntilVisibleAsync(more, box);
            await Expect(box).ToHaveAttributeAsync("aria-checked", "true");
            await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Couper les notifications 1 h" }).ClickAsync();
            var banner = Page.Locator(".dhd-silence");
            await Expect(banner).ToContainTextAsync("sauf les critiques");
            var silence = (await Http.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");
            var until = silence.GetProperty("until").GetDateTimeOffset();
            Assert.Multiple(() =>
            {
                Assert.That(silence.GetProperty("allowCritical").GetBoolean(), Is.True);
                Assert.That(until - DateTimeOffset.UtcNow, Is.InRange(TimeSpan.FromMinutes(55), TimeSpan.FromMinutes(61)), "fin dans une heure");
            });

            // Page 3: Audit, one more line under my name on this datacenter.
            await GotoAsync("/audit");
            var cut = Page.Locator("tr.audit-row").Filter(new() { HasText = "Notifications coupées" }).Filter(new() { HasText = main.Name }).Filter(new() { HasText = person });
            await Expect(cut.First).ToBeVisibleAsync(new() { Timeout = 30_000 });
            Assert.That(await AuditCountAsync(dc, "NotificationSilence"), Is.EqualTo(cuts + 1), "une entrée d'audit de plus");

            // Page 4: Health remains readable during the silence (it is not silenced, only mail, Teams and webhooks).
            await GotoAsync("/health");
            await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Santé");

            // Page 5: the reopened page still carries the silence; "Restore" lifts it and the Audit keeps it.
            await GotoAsync($"/datacenters/{dc}");
            await Expect(banner).ToContainTextAsync("sauf les critiques");
            await banner.GetByRole(AriaRole.Button, new() { Name = "Rétablir" }).ClickAsync();
            await Expect(banner).ToBeHiddenAsync();
            Assert.That((await Http.GetFromJsonAsync<JsonElement>(url)).GetProperty("data").GetProperty("until").ValueKind, Is.EqualTo(JsonValueKind.Null), "plus de coupure");
            await GotoAsync("/audit");
            var restored = Page.Locator("tr.audit-row").Filter(new() { HasText = "Notifications rétablies" }).Filter(new() { HasText = main.Name }).Filter(new() { HasText = person });
            await Expect(restored.First).ToBeVisibleAsync(new() { Timeout = 30_000 });
            Assert.That(await AuditCountAsync(dc, "NotificationSilenceEnd"), Is.EqualTo(ends + 1), "et celle du rétablissement");
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await Http.DeleteAsync(url);
        }
    }

    private static async Task<int> AuditCountAsync(string dc, string action)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"audit?action={action}&datacenterId={dc}"));
        return doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength();
    }
}
