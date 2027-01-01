using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parcours;

/// <summary>Journey 2: the recovery code created in wilco status makes the Health warning disappear, and is not shown again.</summary>
[TestFixture]
public sealed class CoffreParcoursTests : ParcoursTest
{
    [Test]
    public async Task RescueCode_WhenCreatedInTheState_ShouldClearTheHealthWarningAndNeverShowAgain()
    {
        // The vault asks for the arming of one production datacenter, the one the window names.
        foreach (var production in (await Support.StackApi.DatacentersAsync()).Where(d => d.Production))
            await ArmAsync(production.Id);
        var warning = Page.GetByText("Aucun code de secours du coffre", new() { Exact = true });

        // Page 1: Health before. The warning is there as long as no code exists (the database of a previous journey may have one).
        var existed = await ExistsAsync();
        await GotoAsync("/health");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Santé" }).First).ToBeVisibleAsync();
        await WaitHealthLoadedAsync();
        await Expect(warning).ToHaveCountAsync(existed ? 0 : 1);

        // Page 2: wilco status, code creation, shown once then "I wrote it down".
        await GotoAsync("/wilco-state");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Créer un code de secours" });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Créer un code de secours" }), dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Créer le code" }).ClickAsync();
        var shown = dialog.GetByTestId("vault-rescue-code");
        await Expect(shown).ToBeVisibleAsync(new() { Timeout = 20_000 });
        var code = (await shown.Locator("code").InnerTextAsync()).Trim();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Je l'ai noté" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        // Page 3: Health after, the warning is gone.
        await GotoAsync("/health");
        await WaitHealthLoadedAsync();
        await Expect(warning).ToHaveCountAsync(0);

        // Page 4: wilco status reloaded, "created on" without the code.
        await GotoAsync("/wilco-state");
        await Expect(Page.GetByTestId("vault-rescue-state")).ToContainTextAsync("créé le");
        var html = await Page.ContentAsync();
        await Assert.MultipleAsync(async () =>
        {
            Assert.That(code, Does.Match("^([A-HJKMNP-Z2-9]{5}-){4}[A-HJKMNP-Z2-9]{5}$"));
            Assert.That(html, Does.Not.Contain(code), "le code n'est plus affiché après rechargement");
            Assert.That(await Http.GetStringAsync("coffre/secours"), Does.Not.Contain(code), "l'API ne le rend plus");
            Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
        });
    }

    /// <summary>Health rendered: an item other than the searched warning (read through the API) is on screen.</summary>
    private async Task WaitHealthLoadedAsync()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("health"));
        var other = doc.RootElement.GetProperty("data").GetProperty("findings").EnumerateArray()
            .Select(f => f.GetProperty("title").GetString()!).FirstOrDefault(t => t != "Aucun code de secours du coffre");
        if (other is null)
            Assert.Inconclusive("Santé ne rend aucun autre point : rien ne dit que la page est chargée.");
        await Expect(Page.GetByText(other, new() { Exact = true }).First).ToBeVisibleAsync(new() { Timeout = 30_000 });
    }

    private static async Task<bool> ExistsAsync()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("coffre/secours"));
        return doc.RootElement.GetProperty("data").GetProperty("exists").GetBoolean();
    }
}
