using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Connecteurs;

/// <summary>
///     Administration › "Add a production" (binding of a remote production connector) and connection badges of the header, on the local
///     stack. Bindings left pending are cancelled through the API at the end.
/// </summary>
[TestFixture]
public sealed class AjouterProdTests : Support.E2EPageTest
{
    private const string ProdName = "E2E prod";

    private readonly HttpClient _Http = new()
    {
        BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078").TrimEnd('/') + "/api/"),
        Timeout = TimeSpan.FromSeconds(30),
    };

    [SetUp]
    public Task CleanBeforeAsync() => CancelPendingAsync();

    [OneTimeTearDown]
    public async Task CleanAfterAsync()
    {
        await CancelPendingAsync();
        _Http.Dispose();
    }

    [Test]
    public async Task AddProd_WhenCommandCreated_ShouldShowDockerAndLxcCommandsThenCancel()
    {
        var dialog = await OpenDialogAsync();
        await dialog.GetByLabel("Nom de la prod").FillAsync(ProdName);
        var create = dialog.GetByRole(AriaRole.Button, new() { Name = "Créer la commande de liaison" });
        await Expect(create).ToBeDisabledAsync();
        await ChooseFirstDatacenterAsync(dialog);
        await create.ClickAsync();

        await Expect(dialog.Locator("code")).ToContainTextAsync("enroler --coeur https://");
        await Expect(dialog.Locator("code")).ToContainTextAsync("--empreinte-ac");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Copier la commande" })).ToBeVisibleAsync();
        await Expect(dialog.GetByText("Jeton à usage unique")).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Tab, new() { Name = "LXC" }).ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Tab, new() { Name = "LXC" })).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(dialog.Locator("code")).ToContainTextAsync("enroler --coeur https://");

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Annuler", Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        Assert.That(await PendingAfterAsync(), Is.Empty, "« Annuler » doit annuler la liaison créée");
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task AddProd_WhenCreateDoubleClickedThenClosedByEscape_ShouldCreateOneLinkThenRevokeIt()
    {
        var dialog = await OpenDialogAsync();
        await dialog.GetByLabel("Nom de la prod").FillAsync(ProdName);
        await ChooseFirstDatacenterAsync(dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Créer la commande de liaison" }).DblClickAsync();
        await Expect(dialog.Locator("code")).ToContainTextAsync("enroler");
        Assert.That(await PendingAsync(), Has.Count.EqualTo(1), "un double clic ne crée qu'une liaison");

        await CloseByEscapeAsync(dialog);
        Assert.That(await PendingAfterAsync(), Is.Empty, "Échap révoque le jeton pas encore lié");
    }

    [Test]
    public async Task PendingLink_WhenLeftByAClosedTab_ShouldBeShownAndCancellable()
    {
        using var created = await _Http.PostAsJsonAsync("connecteurs", new { nom = ProdName, datacenters = new[] { await FirstDatacenterAsync() } });
        created.EnsureSuccessStatusCode();

        await GotoAsync("/administration");
        var pending = Page.GetByRole(AriaRole.Status).Filter(new() { HasText = ProdName });
        await Expect(pending).ToBeVisibleAsync();
        await pending.GetByRole(AriaRole.Button, new() { Name = "Annuler la liaison" }).ClickAsync();
        await Expect(pending).ToHaveCountAsync(0);
        Assert.That(await PendingAsync(), Is.Empty);
    }

    [Test]
    public async Task ConnectionPill_WhenClickedThenEscape_ShouldOpenAndCloseTheDatacenterPanel()
    {
        await GotoAsync("/");
        var pill = Page.Locator(".infra-family button.infra-pill").First;
        await ClickUntilVisibleAsync(pill, Page.Locator(".infra-family.infra-open"));
        await Expect(pill).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(Page.Locator(".infra-open a.infra-item-name").First).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Escape");
        await Expect(pill).ToHaveAttributeAsync("aria-expanded", "false");
    }

    /// <summary>Tab and Shift+Tab stay in the modal window (shared window): never to the skip link nor to the page behind.</summary>
    [Test]
    public async Task AddProd_WhenTabbing_ShouldKeepTheFocusInsideTheDialog()
    {
        var dialog = await OpenDialogAsync();
        await dialog.GetByLabel("Nom de la prod").FillAsync(ProdName);
        await ChooseFirstDatacenterAsync(dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Créer la commande de liaison" }).ClickAsync();
        await Expect(dialog.Locator("code")).ToContainTextAsync("enroler");

        const string Inside = "(() => { const d = document.activeElement?.closest('dialog'); return !!d && d.open && d.classList.contains('ajouter-prod'); })()";
        for (var i = 0; i < 14; i++)
        {
            await Page.Keyboard.PressAsync("Tab");
            Assert.That(await Page.EvaluateAsync<bool>(Inside), Is.True, $"Tab n° {i + 1} : le focus est sorti de la fenêtre");
        }

        for (var i = 0; i < 14; i++)
        {
            await Page.Keyboard.PressAsync("Shift+Tab");
            Assert.That(await Page.EvaluateAsync<bool>(Inside), Is.True, $"Maj+Tab n° {i + 1} : le focus est sorti de la fenêtre");
        }
    }

    /// <summary>Escape closes; input typed in the window requires a 2nd Escape (shared guard of windows).</summary>
    private async Task CloseByEscapeAsync(ILocator dialog)
    {
        await Page.Keyboard.PressAsync("Escape");
        if (await dialog.GetAttributeAsync("data-esc-armed") == "1")
            await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
    }

    private async Task<ILocator> OpenDialogAsync()
    {
        await GotoAsync("/administration");
        var dialog = Page.GetByRole(AriaRole.Dialog).Filter(new() { Has = Page.GetByRole(AriaRole.Heading, new() { Name = "Ajouter une prod" }) });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Ajouter une prod" }), dialog);
        return dialog;
    }

    private async Task ChooseFirstDatacenterAsync(ILocator dialog)
    {
        await dialog.GetByRole(AriaRole.Combobox).ClickAsync();
        await Page.GetByRole(AriaRole.Option).First.ClickAsync();
        // The open list covers the window (list layer): a click on the title, like a person, closes it.
        var title = await dialog.GetByRole(AriaRole.Heading, new() { Name = "Ajouter une prod" }).BoundingBoxAsync();
        await Page.Mouse.ClickAsync(title!.X + 5, title.Y + 5);
        await Expect(dialog.GetByRole(AriaRole.Combobox)).ToHaveAttributeAsync("aria-expanded", "false");
    }

    private async Task<string> FirstDatacenterAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("datacenters"));
        return doc.RootElement.GetProperty("data")[0].GetProperty("id").GetString()!;
    }

    /// <summary>Pending bindings created by these tests (name <see cref="ProdName" />).</summary>
    private async Task<List<string>> PendingAsync()
    {
        using var doc = JsonDocument.Parse(await _Http.GetStringAsync("connecteurs"));
        return doc.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .Where(c => c.GetProperty("nom").GetString() == ProdName && c.GetProperty("etat").GetString() is "AttenteDemande" or "AttenteLiaison")
            .Select(c => c.GetProperty("id").GetString()!).ToList();
    }

    /// <summary>Bindings pending once the revocation is done (the window closes before the API responds): re-read for 5 s at most.</summary>
    private async Task<List<string>> PendingAfterAsync()
    {
        var pending = await PendingAsync();
        for (var attempt = 0; attempt < 20 && pending.Count > 0; attempt++)
        {
            await Task.Delay(250);
            pending = await PendingAsync();
        }

        return pending;
    }

    private async Task CancelPendingAsync()
    {
        try
        {
            foreach (var id in await PendingAsync())
                await _Http.DeleteAsync("connecteurs/" + Uri.EscapeDataString(id));
        }
        catch (HttpRequestException)
        {
            // Stack absent: the tests are skipped.
        }
    }
}
