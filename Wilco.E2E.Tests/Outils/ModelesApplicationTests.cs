using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Outils;

/// <summary>
///     Tools › Application models: a name with an invisible character is refused in the window (Save greyed out), a valid model
///     is saved then deleted with its toast, even on a server without a files folder.
/// </summary>
[TestFixture]
public sealed class ModelesApplicationTests : Support.E2EPageTest
{
    private static readonly Uri _Api = new(Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078/");

    [Test]
    public async Task Editor_WhenTheNameHoldsAHiddenCharacter_ShouldRefuseItThenSaveAndDeleteAValidTemplate()
    {
        await GotoAsync("/tools/app-templates");
        var open = Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau modèle" });
        await ClickUntilVisibleAsync(open, Page.GetByLabel("Nom", new() { Exact = true }));
        var dialog = Page.GetByRole(AriaRole.Dialog);
        var save = dialog.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" });
        await Page.GetByLabel("Clé", new() { Exact = true }).FillAsync("qa-e2e-app");
        await Page.GetByLabel("Ligne de source").FillAsync("echo source");
        await Page.GetByLabel("Installation", new() { Exact = true }).FillAsync("echo install");

        await Page.GetByLabel("Nom", new() { Exact = true }).FillAsync("Mon‮app");

        await Expect(dialog.GetByText("sans caractère invisible").First).ToBeVisibleAsync();
        await Expect(save).ToBeDisabledAsync();

        await Page.GetByLabel("Nom", new() { Exact = true }).FillAsync("Mon application d'essai");
        await Expect(save).ToBeEnabledAsync();
        await save.ClickAsync();
        var card = Page.GetByText("Mon application d'essai").First;
        await Expect(card).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Supprimer" }).First.ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Supprimer" }).ClickAsync();
        await Expect(Page.GetByText("supprimé").First).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Supprimer" })).ToHaveCountAsync(0);
    }

    [TearDown]
    public async Task CleanUp()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        var list = await api.GetFromJsonAsync<System.Text.Json.Nodes.JsonNode>("api/app-templates");
        foreach (var row in list?["data"]?.AsArray() ?? [])
            if ((string?)row?["key"] == "qa-e2e-app")
                await api.DeleteAsync($"api/app-templates/{(long)row!["id"]!}");
    }
}
