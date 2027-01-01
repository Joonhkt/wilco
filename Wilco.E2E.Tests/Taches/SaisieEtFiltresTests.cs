using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Taches;

/// <summary>
///     Search fields of the lists (Operations, Inventory): what is typed before Blazor has taken over is kept and filters the
///     list; filter bar of Operations: "More" does not make it wrap behind "Filters"; whole Duration column in English.
/// </summary>
[TestFixture]
public sealed class SaisieEtFiltresTests : Support.E2EPageTest
{
    private const string Typed = "zzz-introuvable";

    [TestCase("/tasks?tab=jobs")]
    [TestCase("/inventory")]
    public async Task Search_WhenTypedBeforeTheCircuitConnects_ShouldKeepTheTextAndFilterTheList(string path)
    {
        await Support.StackApi.EnsureOperationsAsync(5);
        // Reference: the unfiltered list.
        await GotoAsync(path);
        var rows = Page.Locator("tbody tr");
        await Expect(rows.Nth(3)).ToBeVisibleAsync();
        var all = await rows.CountAsync();

        // Blazor delayed: we type in the prerendered page, before the interactive circuit.
        var connected = new TaskCompletionSource();
        Page.Console += (_, message) =>
        {
            if (message.Text.Contains("WebSocket connected", StringComparison.Ordinal))
                connected.TrySetResult();
        };
        await Page.RouteAsync("**/_framework/blazor.web.js", async route =>
        {
            await Task.Delay(1500);
            await route.ContinueAsync();
        });
        await Page.GotoAsync(BaseUrl + path, new PageGotoOptions { WaitUntil = WaitUntilState.Commit });
        var search = Page.Locator("input.search-input").First;
        await search.WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await search.FocusAsync();
        await Page.Keyboard.TypeAsync(Typed, new() { Delay = 10 });

        // The prerendered field keeps the typed text until the connection: we only look once the interactive circuit is in place.
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(1000);
        await Expect(Page.Locator("input.search-input").First).ToHaveValueAsync(Typed, new() { Timeout = 20_000 });
        await Expect(Page.Locator("tbody tr")).Not.ToHaveCountAsync(all, new() { Timeout = 20_000 });
    }

    [Test]
    public async Task JobFilters_WhenMoreIsOpenedAt1400_ShouldKeepTheBarInlineWithoutFoldingBehindFilters()
    {
        await GotoAsync("/tasks?tab=jobs");
        var more = Page.GetByRole(AriaRole.Button, new() { Name = "Plus", Exact = true });
        await ClickUntilVisibleAsync(more, Page.GetByPlaceholder("Demandeur"));

        await Expect(Page.GetByPlaceholder("Demandeur")).ToBeVisibleAsync();
        await Expect(more).ToBeVisibleAsync();
        await Expect(Page.Locator("[data-row-fit=filters] .rf-more-btn")).Not.ToBeVisibleAsync();
        // A second click closes it again: the button stayed under the mouse.
        await more.ClickAsync();
        await Expect(Page.GetByPlaceholder("Demandeur")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task JobColumns_WhenEnglishAt1920_ShouldShowDurationInFull()
    {
        // The language is a setting of the person (Account page): set to English, put back to French at the end.
        await GotoAsync("/account");
        var english = Page.Locator(".account-segmented button", new() { HasText = "English" }).First;
        await ClickUntilVisibleAsync(english, Page.Locator("html[lang=en]"));
        try
        {
            await Page.SetViewportSizeAsync(1920, 1000);
            await GotoAsync("/tasks?tab=jobs");
            var header = Page.Locator("thead th", new() { HasTextRegex = new System.Text.RegularExpressions.Regex("^\\s*duration", System.Text.RegularExpressions.RegexOptions.IgnoreCase) });
            await Expect(header.First).ToBeVisibleAsync();
            var cut = await header.First.EvaluateAsync<bool>("e => [e, ...e.querySelectorAll('*')].some(c => c.scrollWidth > c.clientWidth + 1)");
            Assert.That(cut, Is.False, "« DURATION » coupé");
            Assert.That(await header.First.InnerTextAsync(), Does.Not.Contain("…"));
        }
        finally
        {
            await GotoAsync("/account");
            await Page.Locator(".account-segmented button", new() { HasText = "Français" }).First.ClickAsync();
            await Expect(Page.Locator("html[lang=fr]")).ToBeAttachedAsync();
        }
    }

    /// <summary>A scrollbar that comes and goes changes the width at each choice: the row keeps the narrower one, until its width really changes.</summary>
    [Test]
    public async Task RowFit_WhenTheWidthAlternates_ShouldKeepTheNarrowerUntilARealResize()
    {
        await GotoAsync("/tasks");
        var widths = await Page.EvaluateAsync<string>("""
            () => {
                const read = (row, list) => list.map(([width, at]) => rowFit.steady(row, width, at)).join(' ');
                const row = {};
                return [
                    read(row, [[800, 0], [785, 100], [800, 200], [785, 300], [800, 400], [785, 500]]),
                    read(row, [[1000, 600], [985, 5000]]),
                    read({}, [[800, 0], [785, 400], [800, 800], [785, 1200]]),
                    read({}, [[800, 0], [700, 100], [800, 200], [700, 300]])
                ].join(' | ');
            }
            """);

        Assert.That(widths, Is.EqualTo("800 785 800 785 785 785 | 1000 985 | 800 785 800 785 | 800 700 800 700"));
    }
}
