using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Rapports;

/// <summary>Reports (backups, load) and report mail: pages opened without error, layout refused with an invisible character.</summary>
[TestFixture]
public sealed class RapportsTests : Support.E2EPageTest
{
    private static readonly Uri _Api = new(Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078/");

    [TestCase("/reports/backups")]
    [TestCase("/reports/load")]
    public async Task ReportPage_WhenOpened_ShouldShowItsDataWithoutError(string path)
    {
        await GotoAsync(path);

        await Expect(Page.GetByRole(AriaRole.Heading, new() { NameRegex = new System.Text.RegularExpressions.Regex("Rapports|Sauvegardes|Charge") }).First).ToBeVisibleAsync();
        await Expect(Page.GetByText("Erreur inattendue")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ReportMailPage_WhenOpened_ShouldShowTheConfigurator()
    {
        await GotoAsync("/settings/report-mail");

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Mail de rapport" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task ReportMail_WhenTitleHasHiddenCharacter_ShouldBeRefusedWithTheReason()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        var layout = new
        {
            blocks = new[] { new { id = "titre", kind = "Title", title = "a\0b‮c", threshold = 80, byDatacenter = true, count = 2, sort = "Ram", period = "Week", datacenters = Array.Empty<string>(), rings = Array.Empty<object>() } },
            keywords = Array.Empty<object>()
        };

        using var response = await api.PostAsJsonAsync("api/report-mail/preview", layout);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400), body);
            Assert.That(body, Does.Contain("invisible"));
        });
    }

    [Test]
    public async Task LoadReport_WhenRead_ShouldEndTheGeneratedSentenceWithAPeriod()
    {
        await GotoAsync("/reports/load");
        var read = Page.GetByRole(AriaRole.Button, new() { Name = "Lancer" }).First;
        // Reading already kept: the page shows it right away, without a "Run" button.
        await Expect(read.Or(Page.GetByText("Généré le"))).ToBeVisibleAsync();
        // A single click (interactive page, see GotoAsync): the reading may last much longer than the 2 s of a ClickUntilVisibleAsync attempt
        // right after the stack starts, and each new click restarted the reading.
        if (await read.IsVisibleAsync())
        {
            // Several datacenters: "Run" waits for one to be chosen (only one: chosen automatically).
            var first = Page.GetByRole(AriaRole.List, new() { Name = "Datacenters" }).GetByRole(AriaRole.Button).First;
            if (await first.IsVisibleAsync())
                await first.ClickAsync();
            await read.ClickAsync();
        }

        await Expect(Page.Locator("p", new() { HasTextRegex = new System.Text.RegularExpressions.Regex(@"Généré le .*\d{2}:\d{2}\.") }).First).ToBeVisibleAsync(new() { Timeout = 90_000 });
    }

    // Keyboard only: Tab to an object of the mail, Enter opens its properties, Move down / Move up move it (dragging stays with the mouse).
    [Test]
    public async Task ReportMailEditor_WhenUsedWithTheKeyboardOnly_ShouldSelectAndReorderABlock()
    {
        await GotoAsync("/settings/report-mail");
        var slots = Page.Locator(".rm-canvas > .rm-slot");
        await Expect(slots.First).ToBeVisibleAsync();
        var first = slots.First;
        var tags = async () => (await slots.Locator("> .rm-tag").AllInnerTextsAsync()).Select(t => t.Replace(" · sélectionné", "", StringComparison.Ordinal)).ToList();
        var before = await tags();

        // Last button of the palette, then Tab: the first object of the mail takes the focus.
        await Page.Locator(".rm-obj").Last.FocusAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Expect(first).ToBeFocusedAsync();
        await Expect(first).ToHaveAttributeAsync("aria-label", before[0]);

        var down = Page.GetByRole(AriaRole.Button, new() { Name = "Descendre" });
        for (var attempt = 0; attempt < 5 && !await down.IsVisibleAsync(); attempt++)
        {
            await Page.Keyboard.PressAsync("Enter");
            await Task.Delay(300);
        }

        await Expect(down).ToBeEnabledAsync();
        await down.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(slots.Nth(1)).ToHaveAttributeAsync("aria-label", before[0]);
        Assert.That((await tags())[..2], Is.EqualTo(new[] { before[1], before[0] }));

        var up = Page.GetByRole(AriaRole.Button, new() { Name = "Monter" });
        await up.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(slots.First).ToHaveAttributeAsync("aria-label", before[0]);
    }

    [Test]
    public async Task ReportMailEditor_WhenSpaceIsPressedOnABlock_ShouldNotScrollThePage()
    {
        await GotoAsync("/settings/report-mail");
        var first = Page.Locator(".rm-canvas > .rm-slot").First;
        await Expect(first).ToBeVisibleAsync();
        await Page.EvaluateAsync("window.__spacePrevented = null; window.addEventListener('keydown', e => { if (e.key === ' ') window.__spacePrevented = e.defaultPrevented; });");
        await first.FocusAsync();

        await Page.Keyboard.PressAsync(" ");

        Assert.That(await Page.EvaluateAsync<bool?>("window.__spacePrevented"), Is.True, "Espace sur un objet du mail ne fait pas défiler la page");
        Assert.That(await Page.EvaluateAsync<double>("window.scrollY"), Is.Zero);
    }

    [Test]
    public async Task ReportMail_WhenLayoutIsEmptyOrNamesAnUnknownDatacenter_ShouldBeRefusedWithTheReason()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        var empty = new { blocks = Array.Empty<object>(), keywords = Array.Empty<object>() };
        var ghost = new
        {
            blocks = new[] { new { id = "c", kind = "Capacity", title = (string?)null, threshold = 80, byDatacenter = true, count = 2, sort = "Ram", period = "Week", datacenters = new[] { "dc-inexistant-9" }, rings = Array.Empty<object>() } },
            keywords = Array.Empty<object>()
        };

        using var emptyResponse = await api.PostAsJsonAsync("api/report-mail/preview", empty);
        using var ghostResponse = await api.PostAsJsonAsync("api/report-mail/preview", ghost);

        Assert.Multiple(async () =>
        {
            Assert.That((int)emptyResponse.StatusCode, Is.EqualTo(400));
            Assert.That(await emptyResponse.Content.ReadAsStringAsync(), Does.Contain("au moins un objet"));
            Assert.That((int)ghostResponse.StatusCode, Is.EqualTo(400));
            Assert.That(await ghostResponse.Content.ReadAsStringAsync(), Does.Contain("dc-inexistant-9"));
        });
    }

    [Test]
    public async Task LoadCpuTarget_WhenCoresAreOutOfRange_ShouldBeRefusedInFrench()
    {
        using var api = new HttpClient { BaseAddress = _Api };

        using var response = await api.PutAsJsonAsync("api/reports/load/dc-inexistant-9/targets/pve-node-01", new { model = "EPYC", cores = -1, threads = 16 });

        Assert.Multiple(async () =>
        {
            Assert.That((int)response.StatusCode, Is.EqualTo(400));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("doit être compris entre 1 et 2048").And.Not.Contain("must be between"));
        });
    }

    [Test]
    public async Task LoadCpuTarget_WhenModelHasHiddenCharacterOrFieldIsOutOfRange_ShouldBeRefusedWithTheReasonAndFrenchLabels()
    {
        using var api = new HttpClient { BaseAddress = _Api };

        using var hidden = await api.PutAsJsonAsync("api/reports/load/dc-inexistant-9/targets/pve-node-01", new { model = "EPYC\u202E", cores = 8, threads = 16 });
        using var range = await api.PutAsJsonAsync("api/reports/load/dc-inexistant-9/targets/pve-node-01", new { model = "EPYC", cores = 0, threads = 0 });

        Assert.Multiple(async () =>
        {
            Assert.That((int)hidden.StatusCode, Is.EqualTo(400));
            Assert.That(await hidden.Content.ReadAsStringAsync(), Does.Contain("caractère invisible"));
            Assert.That(await range.Content.ReadAsStringAsync(), Does.Contain("« Cœurs »").And.Not.Contain("« Cores »"));
        });
    }

    [Test]
    public async Task VulnerabilityMute_WhenReasonHasHiddenCharacter_ShouldBeRefusedWithTheReason()
    {
        using var api = new HttpClient { BaseAddress = _Api };
        var review = DateTime.Today.AddDays(10).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        using var hiddenReason = await api.PostAsJsonAsync("api/vulnerabilities/mutes", new { kind = 0, value = "CVE-2026-0001", reason = "ra\u202Eison", reviewOn = review });
        using var hiddenValue = await api.PostAsJsonAsync("api/vulnerabilities/mutes", new { kind = 0, value = "CVE\u200B-2026-0001", reason = "raison", reviewOn = review });

        Assert.Multiple(async () =>
        {
            Assert.That((int)hiddenReason.StatusCode, Is.EqualTo(400));
            Assert.That(await hiddenReason.Content.ReadAsStringAsync(), Does.Contain("caractère invisible"));
            Assert.That((int)hiddenValue.StatusCode, Is.EqualTo(400));
        });
    }
}
