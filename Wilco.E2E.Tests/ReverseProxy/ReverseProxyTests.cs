using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.ReverseProxy;

/// <summary>Reverse proxy page on the local stack: a proxy declared for the test (Integrations), read, then removed; nothing is written on a proxy.</summary>
[TestFixture]
public sealed class ReverseProxyTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(60),
    };

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [Test]
    public async Task Page_WhenAHaproxyIsUnreachable_ShouldShowItsCardWithTheReasonAndNoAddButton()
    {
        var name = "e2e-rp-" + Guid.NewGuid().ToString("N")[..6];
        var id = await DeclareHaproxyAsync(name, "dead-proxy.invalid");
        try
        {
            await GotoAsync("/reverse-proxy");
            var card = Page.GetByRole(AriaRole.Region, new() { Name = name, Exact = true });
            await Expect(card).ToContainTextAsync("configuration illisible", new() { Timeout = 60_000 });
            await Expect(card).ToContainTextAsync(name);
            await Expect(card.GetByRole(AriaRole.Button, new() { Name = "Ajouter un site" })).ToHaveCountAsync(0);
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await _Http.DeleteAsync($"reverse-proxies/{id}");
        }
    }

    [Test]
    public async Task AddSite_WhenTheHaproxyIsRead_ShouldOpenOneDialogWithItsFrontendsAndCloseOnEscape()
    {
        var name = "e2e-rp-" + Guid.NewGuid().ToString("N")[..6];
        var id = await DeclareHaproxyAsync(name, "proxy.example.invalid");
        try
        {
            using var read = await _Http.PostAsync($"reverse-proxies/{id}/read", null);
            var state = (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("state").GetString();
            if (state != "Read")
                Assert.Ignore("faux HAProxy absent (Wilco__DemoReverseProxy__ShellUrl non posé sur l'API)");
            using var options = await _Http.GetAsync($"reverse-proxies/{id}/sites/options");
            if (!(await options.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("writable").GetBoolean())
                Assert.Ignore("compte d'écriture ou clé SSH de wilco absents sur la pile locale");

            await GotoAsync("/reverse-proxy");
            var card = Page.GetByRole(AriaRole.Region, new() { Name = name, Exact = true });
            var add = card.GetByRole(AriaRole.Button, new() { Name = "Ajouter un site" });
            await Expect(add).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var dialog = Page.GetByRole(AriaRole.Dialog);
            await ClickUntilVisibleAsync(add, dialog);

            await Expect(dialog.GetByLabel("Nom du site")).ToBeVisibleAsync();
            await Expect(dialog).ToContainTextAsync("Frontend");
            await Expect(dialog).ToHaveCountAsync(1);
            await Page.Keyboard.PressAsync("Escape");
            await Expect(dialog).ToBeHiddenAsync();
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await _Http.DeleteAsync($"reverse-proxies/{id}");
        }
    }

    /// <summary>
    ///     "Connect" a proxy that no QEMU agent can reach: light red frame that says so, "Automatic" greyed out, "Manual" chosen,
    ///     and "Check" in the footer, next to "Close" (never in the body), still only one after a change of level.
    /// </summary>
    [Test]
    public async Task Connect_WhenNoAgentCanDropTheKey_ShouldSayItInLightRedAndPutVerifyInTheFooterNextToClose()
    {
        var name = "e2e-rp-" + Guid.NewGuid().ToString("N")[..6];
        var id = await DeclareHaproxyAsync(name, "dead-proxy.invalid");
        try
        {
            await GotoAsync("/reverse-proxy");
            var connect = Page.GetByRole(AriaRole.Region, new() { Name = name, Exact = true }).GetByRole(AriaRole.Button, new() { Name = "Connecter" });
            await Expect(connect).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var dialog = Page.GetByRole(AriaRole.Dialog);
            await ClickUntilVisibleAsync(connect, dialog);

            var notice = dialog.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Dépôt automatique impossible" });
            await Expect(notice).ToBeVisibleAsync(new() { Timeout = 60_000 });
            var colors = await notice.EvaluateAsync<string[]>(
                "e => { const p = document.createElement('i'); p.style.background = 'var(--danger-bg)'; e.appendChild(p); const want = getComputedStyle(p).backgroundColor; p.remove(); return [getComputedStyle(e).backgroundColor, want]; }");
            Assert.That(colors[0], Is.EqualTo(colors[1]).And.Not.EqualTo("rgba(0, 0, 0, 0)"), "fond rouge clair du thème (--danger-bg)");
            await Expect(dialog.GetByRole(AriaRole.Radio, new() { Name = "Automatique" })).ToBeDisabledAsync();
            await Expect(dialog.GetByRole(AriaRole.Radio, new() { Name = "Manuel" })).ToHaveAttributeAsync("aria-checked", "true");

            var footer = dialog.Locator("footer.dialog-footer");
            var verify = footer.GetByRole(AriaRole.Button, new() { Name = "Vérifier" });
            await Expect(verify).ToHaveCountAsync(1);
            await Expect(footer.GetByRole(AriaRole.Button, new() { Name = "Fermer" })).ToBeVisibleAsync();
            await Expect(dialog.Locator(".dialog-content").GetByRole(AriaRole.Button, new() { Name = "Vérifier" })).ToHaveCountAsync(0);

            // Other level: a new block replaces the old one, the footer follows (only one "Check", that of the displayed block).
            var write = dialog.GetByRole(AriaRole.Radio, new() { Name = "Lecture et écriture" });
            if (await write.IsEnabledAsync())
            {
                await write.ClickAsync();
                await Expect(dialog).ToContainTextAsync("Compte d'écriture", new() { Timeout = 60_000 });
                await Expect(verify).ToHaveCountAsync(1);
                await Expect(dialog.Locator(".dialog-content").GetByRole(AriaRole.Button, new() { Name = "Vérifier" })).ToHaveCountAsync(0);
            }

            await footer.GetByRole(AriaRole.Button, new() { Name = "Fermer" }).ClickAsync();
            await Expect(dialog).ToBeHiddenAsync();
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        }
        finally
        {
            await _Http.DeleteAsync($"reverse-proxies/{id}");
        }
    }

    private async Task<string> DeclareHaproxyAsync(string name, string address)
    {
        using var response = await _Http.PostAsJsonAsync("reverse-proxies", new
        {
            name, kind = "HaProxy", address, username = "wilco-ro", configPath = "/etc/haproxy/haproxy.cfg"
        });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (!response.IsSuccessStatusCode)
            Assert.Ignore($"proxy non déclaré ({(int)response.StatusCode}) : rôle sans Intégrations sur la pile locale");
        return body.GetProperty("data").GetProperty("id").GetString()!;
    }
}
