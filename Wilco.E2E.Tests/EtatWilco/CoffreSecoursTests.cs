using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.EtatWilco;

/// <summary>Vault recovery code (wilco status): created in its window, shown once, never again after "I wrote it down" nor on reload.</summary>
[TestFixture]
public sealed partial class CoffreSecoursTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly List<string> _Armed = [];

    [GeneratedRegex("^([A-HJKMNP-Z2-9]{5}-){4}[A-HJKMNP-Z2-9]{5}$")]
    private static partial Regex CodeShape();

    [OneTimeTearDown]
    public void DisposeHttp() => _Http.Dispose();

    [SetUp]
    public async Task ArmAllAsync()
    {
        var body = await _Http.GetFromJsonAsync<JsonElement>("datacenters");
        foreach (var dc in body.GetProperty("data").EnumerateArray())
        {
            var id = dc.GetProperty("id").GetString()!;
            using var challenge = JsonDocument.Parse(await (await _Http.PostAsync($"datacenters/{id}/arming/challenge", null)).Content.ReadAsStringAsync());
            var data = challenge.RootElement.GetProperty("data");
            (await _Http.PostAsJsonAsync($"datacenters/{id}/arming", new { challengeId = data.GetProperty("challengeId").GetString(), code = data.GetProperty("code").GetString() }))
                .EnsureSuccessStatusCode();
            _Armed.Add(id);
        }
    }

    [TearDown]
    public async Task DisarmAsync()
    {
        foreach (var id in _Armed)
            await _Http.DeleteAsync($"datacenters/{id}/arming");
        _Armed.Clear();
    }

    [Test]
    public async Task RescueCode_WhenCreated_ShouldBeShownOnceThenNeverAgain()
    {
        await GotoAsync("/wilco-state");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Créer un code de secours" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Créer un code de secours" }), dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Créer le code" }).ClickAsync();

        var shown = dialog.GetByTestId("vault-rescue-code");
        await Expect(shown).ToBeVisibleAsync(new() { Timeout = 20000 });
        var code = (await shown.Locator("code").InnerTextAsync()).Trim();
        await Expect(dialog.GetByText("il ne sera plus jamais affiché")).ToBeVisibleAsync();
        await Page.ScreenshotAsync(new() { Path = Environment.GetEnvironmentVariable("WILCO_E2E_SHOTS") is { } dir ? Path.Combine(dir, "coffre-secours.png") : "coffre-secours.png" });
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Je l'ai noté" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        await Page.ReloadAsync();
        await Expect(Page.GetByTestId("vault-rescue-state")).ToContainTextAsync("créé le");
        var html = await Page.ContentAsync();
        var state = await _Http.GetStringAsync("coffre/secours");

        Assert.Multiple(() =>
        {
            Assert.That(code, Does.Match(CodeShape()));
            Assert.That(html, Does.Not.Contain(code), "le code n'est plus affiché après rechargement");
            Assert.That(state, Does.Not.Contain(code), "l'API ne le rend plus");
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        });
    }

    [Test]
    public async Task RescueCode_WhenShown_ShouldNotCloseByCrossOrEscapeBeforeNoted()
    {
        await GotoAsync("/wilco-state");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Créer un code de secours" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Créer un code de secours" }), dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Créer le code" }).ClickAsync();
        await Expect(dialog.GetByTestId("vault-rescue-code")).ToBeVisibleAsync(new() { Timeout = 20000 });

        await Page.Keyboard.PressAsync("Escape");
        await Page.WaitForTimeoutAsync(500);
        var cross = await dialog.GetByRole(AriaRole.Button, new() { Name = "Fermer", Exact = true }).CountAsync();
        var stillShown = await dialog.GetByTestId("vault-rescue-code").IsVisibleAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Je l'ai noté" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stillShown, Is.True, "Échap ne ferme pas la fenêtre avant « Je l'ai noté »");
            Assert.That(cross, Is.Zero, "pas de croix tant que le code est affiché");
        });
    }

    [Test]
    public async Task RestoreDialog_WhenReopenedAfterTyping_ShouldNotRefillTheRescueCode()
    {
        await GotoAsync("/wilco-state");
        var open = Page.GetByRole(AriaRole.Button, new() { Name = "Restaurer avec le code de secours" });
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Restaurer avec le code de secours" });
        if (await open.CountAsync() == 0)
        {
            var create = Page.GetByRole(AriaRole.Dialog, new() { Name = "Créer un code de secours" });
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Créer un code de secours" }), create);
            await create.GetByRole(AriaRole.Button, new() { Name = "Créer le code" }).ClickAsync();
            await create.GetByRole(AriaRole.Button, new() { Name = "Je l'ai noté" }).ClickAsync(new() { Timeout = 20000 });
        }

        await ClickUntilVisibleAsync(open, dialog);
        var field = dialog.GetByPlaceholder("XXXXX-XXXXX-XXXXX-XXXXX-XXXXX");
        await field.PressSequentiallyAsync("ABCDE-FGHJK-MNPQR-STUVW-XYZ23");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await open.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(800);

        Assert.That(await field.InputValueAsync(), Is.Empty, "le code de secours tapé n'est pas gardé ni remis dans la fenêtre rouverte");
    }
}
