using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Parametres;

/// <summary>
///     Input kept before Blazor is interactive (early-input.js): once the page is interactive, it is no longer replayed in a field
///     that looks like a removed field (version channels: renaming the last line then removing it does not rename the first one).
/// </summary>
[TestFixture]
public sealed class SaisieAvanceTests : Support.E2EPageTest
{
    [Test]
    public async Task Channels_WhenLastRowIsRenamedThenRemoved_ShouldLeaveTheFirstRowName()
    {
        await GotoAsync("/settings?p=clients.versions.canaux");
        var editor = Page.GetByRole(AriaRole.Group, new() { Name = "Canaux de versions" });
        var names = editor.GetByRole(AriaRole.Textbox, new() { Name = "Nom du canal" });
        await Expect(editor).ToBeVisibleAsync();
        for (var n = await names.CountAsync(); n < 2; n++)
        {
            await editor.GetByRole(AriaRole.Button, new() { Name = "Ajouter un canal" }).ClickAsync();
            await Expect(names).ToHaveCountAsync(n + 1);
        }

        var count = await names.CountAsync();
        await names.First.FillAsync("Alpha");
        await Expect(names.First).ToHaveValueAsync("Alpha");
        await names.Last.PressSequentiallyAsync("Beta");

        await editor.GetByRole(AriaRole.Button, new() { Name = "Retirer le canal" }).Last.ClickAsync();
        await Expect(names).ToHaveCountAsync(count - 1);
        await Page.WaitForTimeoutAsync(800);

        await Expect(names.First).ToHaveValueAsync("Alpha");
    }
}
