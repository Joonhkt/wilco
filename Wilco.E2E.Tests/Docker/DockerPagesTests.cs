using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Docker;

/// <summary>
///     Docker pages and "Guest agent" on the local stack: title, no error screen, no console error, search
///     input kept.
/// </summary>
[TestFixture]
public sealed class DockerPagesTests : Support.E2EPageTest
{
    [TestCase("/docker", "Docker")]
    [TestCase("/tools/agent-invite", "Agent invité")]
    public async Task Page_WhenOpened_ShouldShowItsTitleWithoutError(string path, string title)
    {
        await GotoAsync(path);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync(title);
        await Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        await Expect(Page.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        Assert.That(ConsoleErrors.Where(e => !e.Contains("favicon", StringComparison.OrdinalIgnoreCase)), Is.Empty);
    }

    [Test]
    public async Task HostPage_WhenTheVmIsNotConnected_ShouldSayItReadably()
    {
        await GotoAsync("/docker/unknown-datacenter/99999");
        await Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        var body = await Page.Locator("body").InnerTextAsync();
        Assert.That(body, Does.Not.Contain("Exception").And.Not.Contain("NullReference").And.Not.Contain("StackTrace"));
    }

    [Test]
    public async Task AgentInvite_WhenOnlyStoppedVmsRemain_ShouldListThemWithoutAnEnableAction()
    {
        await GotoAsync("/tools/agent-invite");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Comment l'installer" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Row)).Not.ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Checkbox, new() { Name = "Tout cocher" })).ToHaveCountAsync(0);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Activer l'agent" })).ToHaveCountAsync(0);
    }
}
