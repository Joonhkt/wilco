using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Compte;

/// <summary>My account › API/MCP keys › "Give a mandate": the focus starts on the first field (Actions), step 2 says how long the code is valid.</summary>
[TestFixture]
public sealed class MandatTests : Support.E2EPageTest
{
    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    private long? _Key;

    [TearDown]
    public async Task RevokeAsync()
    {
        if (_Key is { } id)
            await _Http.DeleteAsync($"me/tokens/{id}");
        _Http.Dispose();
    }

    [Test]
    public async Task Give_WhenTheDialogOpens_ShouldFocusTheGesturesAndShowHowLongTheCodeIsValid()
    {
        if (await new Armement.ArmementApi().ProductionAsync() is null)
            Assert.Ignore("aucun datacenter de production sur la pile locale.");
        var name = "e2e-mandat-" + Guid.NewGuid().ToString("N")[..6];
        var created = await _Http.PostAsJsonAsync("me/tokens", new { name, days = 1, scope = "*:w" });
        using (var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
            _Key = doc.RootElement.GetProperty("data").GetProperty("info").GetProperty("id").GetInt64();

        await GotoAsync("/account#jetons");
        var item = Page.Locator("li.tokens-item", new() { HasText = name });
        await ClickUntilVisibleAsync(item.GetByRole(AriaRole.Button, new() { Name = "Mandats" }), Page.GetByRole(AriaRole.Button, new() { Name = "Donner un mandat" }));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Donner un mandat" }).ClickAsync();
        var dialog = Page.Locator("dialog.mandate-dialog");
        var gestures = dialog.GetByRole(AriaRole.Combobox, new() { Name = "Gestes du mandat" });

        await Expect(gestures).ToBeFocusedAsync();

        await gestures.ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Disabled = false }).First.ClickAsync();
        await Page.Keyboard.PressAsync("Escape");
        var group = dialog.GetByRole(AriaRole.Combobox, new() { Name = "Groupe d'objets du mandat" });
        await group.ClickAsync();
        await Page.GetByRole(AriaRole.Option).First.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Continuer" }).ClickAsync();
        var confirm = dialog;
        await Expect(confirm.GetByRole(AriaRole.Button, new() { Name = "Donner le mandat" })).ToBeVisibleAsync();
        if (!await confirm.GetByText("Code à 4 chiffres").IsVisibleAsync())
            Assert.Ignore("le premier groupe ne demande pas de code.");

        await Expect(confirm.GetByTestId("mandate-code-validity")).ToHaveTextAsync(new Regex(@"Valable \d+ s"));
    }
}
