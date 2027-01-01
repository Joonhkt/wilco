using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Smoke;

[TestFixture]
public sealed class AccueilTests : Support.E2EPageTest
{
    [Test]
    public async Task Home_WhenOpened_ShouldShowSideMenuWithoutConsoleError()
    {
        await GotoAsync("/");

        await Expect(Page.GetByRole(AriaRole.Navigation).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Icons_WhenOpened_ShouldBeDrawnWithTheFontOfWilco()
    {
        await GotoAsync("/");

        await Page.WaitForFunctionAsync("() => [...document.fonts].some(f => f.family.includes('bootstrap-icons') && f.status === 'loaded')");
    }

    [Test]
    public async Task Inventory_WhenOpened_ShouldListGuestsFromFakePve()
    {
        await GotoAsync("/inventory");

        // Header + at least one VM or container line.
        await Expect(Page.GetByRole(AriaRole.Row).Nth(1)).ToBeVisibleAsync();
        Assert.That(await Page.GetByRole(AriaRole.Row).CountAsync(), Is.GreaterThan(1));
    }
}
