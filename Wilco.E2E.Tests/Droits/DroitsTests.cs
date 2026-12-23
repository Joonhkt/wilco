using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Droits;

/// <summary>Permissions page (local stack, Dev admin user): tabs, and refusal of an invalid local account identifier without creating anything.</summary>
[TestFixture]
public sealed class DroitsTests : Support.E2EPageTest
{
    [Test]
    public async Task Rights_WhenOpened_ShouldShowTheTabsAndTheNewAccountButtonWithoutConsoleError()
    {
        await GotoAsync("/rights");

        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau compte local" })).ToBeVisibleAsync();
        foreach (var tab in new[] { "Personnes", "Groupes reliés", "Objets", "Rôles" })
            await Expect(Page.GetByText(tab, new() { Exact = true }).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task NewLocalAccount_WhenTheIdentifierIsInvalid_ShouldShowTheRuleAndCreateNothing()
    {
        await GotoAsync("/rights");
        var login = Page.GetByLabel("Identifiant", new() { Exact = true });
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau compte local" }), login);

        await login.FillAsync("Mauvais/Nom");
        await Page.GetByLabel("Nom affiché").FillAsync("Essai invalide");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Enregistrer" }).ClickAsync();

        await Expect(Page.GetByText("Identifiant : 2 à 50 caractères", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Essai invalide", new() { Exact = true })).ToHaveCountAsync(0);
    }
}
