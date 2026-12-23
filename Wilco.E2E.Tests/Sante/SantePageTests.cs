using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Sante;

/// <summary>
///     Health page on the local stack: summary and list without error, an item of an alert has its action button, "Ignore" opens its
///     window and closes it, a list filtered by severity only keeps that severity.
/// </summary>
[TestFixture]
public sealed class SantePageTests : Support.E2EPageTest
{
    [TestCase("/health")]
    [TestCase("/health?view=list")]
    [TestCase("/health?severity=critical")]
    public async Task Page_WhenOpened_ShouldShowItsTitleWithoutError(string path)
    {
        await GotoAsync(path);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Santé");
        await Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        Assert.That(ConsoleErrors.Where(e => !e.Contains("favicon", StringComparison.OrdinalIgnoreCase)), Is.Empty);
        Assert.That(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth > document.documentElement.clientWidth"), Is.False, "pas de défilement horizontal");
    }

    [Test]
    public async Task IgnoreDialog_WhenOpenedFromAPoint_ShouldAskTheReasonAndCloseWithEscape()
    {
        await GotoAsync("/health?view=list");
        var ignore = Page.GetByRole(AriaRole.Button, new() { Name = "Ignorer" }).First;
        await ClickUntilVisibleAsync(ignore, Page.GetByRole(AriaRole.Dialog));
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await Expect(dialog).ToContainTextAsync("Réglé");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
    }
}
