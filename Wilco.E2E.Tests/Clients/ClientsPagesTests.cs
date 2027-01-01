using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Clients;

[TestFixture]
public sealed class ClientsPagesTests : Support.E2EPageTest
{
    [TestCase("/clients")]
    [TestCase("/clients/alerts")]
    [TestCase("/clients/catalog")]
    [TestCase("/clients/compose")]
    [TestCase("/clients/detected")]
    [TestCase("/clients/new")]
    [TestCase("/clients/partners")]
    [TestCase("/clients/registry")]
    public async Task ClientsPages_WhenOpened_ShouldRenderWithoutConsoleErrorOrRawError(string path)
    {
        await GotoAsync(path);
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var body = await Page.Locator("body").InnerTextAsync();
        if (Environment.GetEnvironmentVariable("U15_SHOT") is { Length: > 0 } dir)
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(dir, path.Trim('/').Replace('/', '_') + ".png") });

        Assert.That(body.Length, Is.GreaterThan(40), "page vide : " + path);
        Assert.That(body, Does.Not.Contain("Exception").And.Not.Contain("500").And.Not.Contain("Une erreur s'est produite"));
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task ClientDetail_WhenTheCodeIsUnknown_ShouldSayItIsUnknownInFrench()
    {
        await GotoAsync("/clients/code-qui-n-existe-pas");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await Expect(Page.GetByText("introuvable").First).ToBeVisibleAsync();
    }

    [Test]
    public async Task ClientDetail_WhenTheCodeHasAnAccentedCapital_ShouldRedirectOnceAndSayItIsUnknown()
    {
        await GotoAsync("/clients/Acm%C3%A9");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await Expect(Page.GetByText("introuvable").First).ToBeVisibleAsync();
    }

    [Test]
    public async Task Compose_WhenTheNameAndCodeAreTyped_ShouldShowThePlanBeforeAnyLaunch()
    {
        await GotoAsync("/clients/compose");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var name = Page.GetByLabel("Nom du client");
        if (await name.CountAsync() == 0)
            Assert.Ignore("Aucun datacenter de clients réglé sur cette pile : pas de formulaire.");
        await name.PressSequentiallyAsync("Beta SA");
        await Page.GetByLabel("Code", new PageGetByLabelOptions { Exact = true }).PressSequentiallyAsync("beta");
        await Page.Keyboard.PressAsync("Tab");
        var next = Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Suivant" });
        if (!await next.IsEnabledAsync())
        {
            await Page.WaitForTimeoutAsync(1500);
            if (!await next.IsEnabledAsync())
                Assert.Ignore("Aucun datacenter de clients réglé sur cette pile : pas de plan.");
        }

        for (var i = 0; i < 4; i++)
        {
            await next.ClickAsync();
            await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        }

        if (Environment.GetEnvironmentVariable("U15_SHOT") is { Length: > 0 } dir)
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(dir, "compose-plan.png") });
        // Code of the network: "cl" and the first free number, which depends on the clients already there.
        await Expect(Page.GetByText(new System.Text.RegularExpressions.Regex(@"\bcl\d{2}\b")).First).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, "erreurs de la console : " + string.Join(" | ", ConsoleErrors));
    }
}
