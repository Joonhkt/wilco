using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Armement;

/// <summary>My account › Passkeys (simulated passkeys of development authentication): add, rename, remove.</summary>
[TestFixture]
public sealed class MesPasskeysTests : Support.E2EPageTest
{
    private readonly ArmementApi _Api = new();

    [SetUp]
    public Task ResetAsync() => _Api.KeepOneActivePasskeyAsync();

    [OneTimeTearDown]
    public async Task CleanAsync()
    {
        await _Api.KeepOneActivePasskeyAsync();
        _Api.Dispose();
    }

    [Test]
    public async Task Passkeys_WhenAddedRenamedThenRemoved_ShouldFollowInTheList()
    {
        await GotoAsync("/account#passkeys");
        var block = Page.GetByRole(AriaRole.Region, new() { Name = "Passkeys" });
        await block.GetByRole(AriaRole.Button, new() { Name = "Ajouter", Exact = true }).ClickAsync();
        await block.GetByLabel("Nom", new() { Exact = true }).FillAsync("E2E secours");
        await block.GetByRole(AriaRole.Button, new() { Name = "Créer la passkey" }).ClickAsync();
        // Person who already has an active passkey: the new one waits for an admin's countersignature.
        await Expect(block.GetByText("E2E secours")).ToBeVisibleAsync();
        await Expect(block.GetByText("En attente de la contresignature d'un admin")).ToBeVisibleAsync();

        await block.GetByRole(AriaRole.Button, new() { Name = "Renommer E2E secours" }).ClickAsync();
        await block.GetByLabel("Nom de la passkey").FillAsync("E2E renommée");
        await block.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();
        await Expect(block.GetByText("E2E renommée")).ToBeVisibleAsync();

        await block.GetByRole(AriaRole.Button, new() { Name = "Retirer E2E renommée" }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Retirer E2E renommée" }).ClickAsync();
        await Expect(block.GetByText("E2E renommée")).ToBeHiddenAsync();
        Assert.That((await _Api.PasskeysAsync()).Count(p => !p.Pending), Is.EqualTo(1));
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    // With the keyboard: the pencil puts the focus in the field; an empty name + Enter says so.
    [Test]
    public async Task Rename_WhenThePencilIsClicked_ShouldFocusTheFieldAndAskForAName()
    {
        var active = (await _Api.PasskeysAsync()).Single(p => !p.Pending);
        await GotoAsync("/account#passkeys");
        var block = Page.GetByRole(AriaRole.Region, new() { Name = "Passkeys" });

        await block.GetByRole(AriaRole.Button, new() { Name = $"Renommer {active.Name}" }).ClickAsync();
        var field = block.GetByLabel("Nom de la passkey");
        await Expect(field).ToBeFocusedAsync();
        await field.FillAsync("   ");
        await field.PressAsync("Enter");

        await Expect(block.GetByRole(AriaRole.Alert)).ToContainTextAsync("Le nom est requis");
    }

    // 390 px: the sub-lines wrap, never cut by "…".
    [Test]
    public async Task SubLine_WhenNarrow_ShouldWrapWithoutAnEllipsis()
    {
        await Page.SetViewportSizeAsync(390, 800);
        await GotoAsync("/account#passkeys");
        var block = Page.GetByRole(AriaRole.Region, new() { Name = "Passkeys" });
        var line = block.Locator(".acct-row-text small").First;
        await Expect(line).ToBeVisibleAsync();

        var cut = await line.EvaluateAsync<bool>("e => getComputedStyle(e).textOverflow === 'ellipsis' || e.scrollWidth > e.clientWidth");

        Assert.That(cut, Is.False, "la sous-ligne est coupée par « … » à 390 px");
    }

    [Test]
    public async Task RemoveButton_WhenOnlyActivePasskeyBesidesAPendingOne_ShouldBeDisabledOnTheActiveOnly()
    {
        // Connector rule: the last ACTIVE passkey cannot be removed; a pending passkey can always be removed.
        await _Api.RegisterSimulatedAsync("E2E en attente");
        var active = (await _Api.PasskeysAsync()).Single(p => !p.Pending);

        await GotoAsync("/account#passkeys");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = $"Retirer {active.Name}" })).ToBeDisabledAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Retirer E2E en attente" })).ToBeEnabledAsync();
    }
}
