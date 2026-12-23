using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Reseau;

[TestFixture]
public sealed class ProfilsPareFeuTests : Support.E2EPageTest
{
    [Test]
    public async Task FirewallProfiles_WhenOpened_ShouldListTheBuiltinProfilesWithoutConsoleError()
    {
        await GotoAsync("/tools/firewall-profiles");

        await Expect(Page.GetByText("Ping", new PageGetByTextOptions { Exact = true }).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task FirewallProfiles_WhenTheInterfaceIsFrench_ShouldShowTheVariableLabelsOfTheBuiltinCardsInFrench()
    {
        await GotoAsync("/tools/firewall-profiles");

        await Expect(Page.GetByText("demande", new PageGetByTextOptions { Exact = false }).First).ToBeVisibleAsync();
        await Expect(Page.GetByText("Access from")).ToHaveCountAsync(0);
        await Expect(Page.GetByText("Administration (SSH) from")).ToHaveCountAsync(0);
        await Expect(Page.GetByText("Accès depuis").First).ToBeVisibleAsync();
    }
}
