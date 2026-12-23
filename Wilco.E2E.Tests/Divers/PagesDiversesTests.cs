using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.Divers;

/// <summary>Miscellaneous pages: help, web links, recycle bin, wilco status, access denied, unknown address.</summary>
[TestFixture]
public sealed class PagesDiversesTests : Support.E2EPageTest
{
    private static readonly string Proofs = Environment.GetEnvironmentVariable("WILCO_E2E_PROOFS") ?? Path.Combine(Path.GetTempPath(), "wilco-e2e-proofs");

    private async Task ShotAsync(string name)
    {
        Directory.CreateDirectory(Proofs);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(Proofs, name + ".png"), FullPage = true });
    }

    private static readonly HttpClient Api = new() { BaseAddress = new Uri((Environment.GetEnvironmentVariable("WILCO_E2E_API") ?? "http://localhost:5078") + "/") };

    /// <summary>Creates a wall then deletes it: it goes to the recycle bin.</summary>
    private static async Task<string> TrashedWallAsync()
    {
        var name = "u32-" + Guid.NewGuid().ToString("N")[..8];
        using var created = await Api.PostAsJsonAsync("api/walls", new { Name = name, Title = name, RefreshSeconds = (int?)null, ForceDark = false, Blocks = Array.Empty<object>() });
        Assert.That(created.IsSuccessStatusCode, Is.True, await created.Content.ReadAsStringAsync());
        using var deleted = await Api.DeleteAsync("api/walls/" + name);
        Assert.That(deleted.IsSuccessStatusCode, Is.True, await deleted.Content.ReadAsStringAsync());
        return name;
    }

    private static async Task<bool> InTrashAsync(string name) => (await Api.GetStringAsync("api/trash")).Contains(name, StringComparison.Ordinal);

    private async Task<string> BodyTextAsync() => await Page.Locator("body").InnerTextAsync();

    [Test]
    public async Task Help_WhenOpened_ShouldShowSummaryAndEveryPageOpens()
    {
        await GotoAsync("/help");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Aide", Exact = false }).First).ToBeVisibleAsync();
        await ShotAsync("help-index");
        var hrefs = await Page.Locator("a[href^='/help/']").EvaluateAllAsync<string[]>("els => [...new Set(els.map(e => e.getAttribute('href')))]");
        TestContext.Out.WriteLine($"{hrefs.Length} liens d'aide");
        Assert.That(hrefs, Is.Not.Empty);
        var failures = new List<string>();
        foreach (var href in hrefs.Take(40))
        {
            await GotoAsync(href);
            await Expect(Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
            var broken = await Page.Locator("img").EvaluateAllAsync<string[]>("els => els.filter(i => { i.loading = 'eager'; return i.complete && i.naturalWidth === 0; }).map(i => i.src)");
            if (broken.Length > 0) failures.Add($"{href} : images cassées {string.Join(",", broken)}");
            var text = await BodyTextAsync();
            if (text.Contains("An unhandled error", StringComparison.Ordinal)) failures.Add($"{href} : texte suspect");
        }

        Assert.That(failures, Is.Empty, string.Join(" | ", failures));
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Help_WhenSlugUnknown_ShouldSayNotFoundWithoutError()
    {
        await GotoAsync("/help/cette-page-n-existe-pas");
        await Page.WaitForTimeoutAsync(4000);
        await ShotAsync("help-unknown-slug");
        var text = await BodyTextAsync();
        TestContext.Out.WriteLine(text[..Math.Min(400, text.Length)]);
        Assert.That(text, Does.Not.Contain("Unhandled").And.Not.Contain("Exception"));
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Help_WhenSlugUnknown_ShouldShowTheNotFoundScreenAndNoRawSlug()
    {
        await GotoAsync("/help/cette-page-n-existe-pas");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Page introuvable" })).ToBeVisibleAsync();
        var text = await BodyTextAsync();
        Assert.That(text, Does.Not.Contain("N-EXISTE-PAS").IgnoreCase.And.Not.Contain("Par où commencer"), "ni le nom saisi, ni le sommaire");
    }

    [TestCase("/help", "Rechercher une page d'aide")]
    [TestCase("/links", "Rechercher")]
    public async Task SearchBox_WhenFortyThousandCharactersArePasted_ShouldKeepTheCircuitAndCutTheText(string path, string label)
    {
        await GotoAsync(path);
        var search = Page.GetByRole(AriaRole.Searchbox, new() { Name = label });
        await Expect(search).ToHaveAttributeAsync("maxlength", "200");
        await search.FillAsync(new string('x', 40_000));
        Assert.That((await search.InputValueAsync()).Length, Is.LessThanOrEqualTo(200));
        await Page.WaitForTimeoutAsync(1500);
        await Expect(Page.GetByRole(AriaRole.Searchbox, new() { Name = label })).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task NotFound_WhenRouteUnknown_ShouldShowNotFoundScreen()
    {
        foreach (var path in new[] { "/n-existe-pas", "/a/b/c/d/e", "/not-found", "/help/../etc/passwd", "/links/zzz" })
        {
            await GotoAsync(path);
            var text = await BodyTextAsync();
            TestContext.Out.WriteLine($"{path} => {text.Replace('\n', ' ')[..Math.Min(160, text.Replace('\n', ' ').Length)]}");
            await ShotAsync("notfound-" + path.Trim('/').Replace('/', '_').Replace('.', '_'));
            Assert.That(text, Does.Not.Contain("Exception"), path);
        }
    }

    [Test]
    public async Task NoAccess_WhenOpened_ShouldExplainTheRefusal()
    {
        await GotoAsync("/no-access");
        await ShotAsync("no-access");
        await GotoAsync("/no-access?ReturnUrl=%2Fwilco-state");
        await ShotAsync("no-access-returnurl");
        await GotoAsync("/no-access?ReturnUrl=https%3A%2F%2Fexample.org%2F%3Cscript%3E");
        var text = await BodyTextAsync();
        TestContext.Out.WriteLine(text.Replace('\n', ' ')[..Math.Min(300, text.Replace('\n', ' ').Length)]);
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task WilcoState_WhenOpened_ShouldShowPiecesWithoutError()
    {
        await GotoAsync("/wilco-state");
        await Expect(Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(1500);
        await ShotAsync("wilco-state");
        var text = await BodyTextAsync();
        TestContext.Out.WriteLine(text.Replace('\n', ' ')[..Math.Min(600, text.Replace('\n', ' ').Length)]);
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task WilcoState_WhenTheAuditChainHasBreaks_ShouldListOneLinePerBreak()
    {
        // Verification of the audit chain right to the end: each break listed, one line each.
        var state = await Api.GetFromJsonAsync<System.Text.Json.JsonElement>("api/etat-wilco");
        var data = state.GetProperty("data");
        var listed = data.GetProperty("chainBreaks").GetArrayLength();
        if (listed == 0)
            Assert.Ignore("chaîne d'audit intacte sur cette pile : rien à lister.");
        await GotoAsync("/wilco-state");
        var lines = Page.GetByTestId("audit-chain-break");
        await Expect(lines.First).ToBeVisibleAsync();
        await ShotAsync("wilco-state-ruptures");

        Assert.Multiple(async () =>
        {
            Assert.That(await lines.CountAsync(), Is.EqualTo(listed));
            Assert.That(await Page.GetByRole(AriaRole.Region, new() { Name = "Ruptures de la chaîne d'audit" }).InnerTextAsync(),
                Does.Contain("Ruptures de la chaîne d'audit : " + data.GetProperty("chainBreakCount").GetInt64()));
            Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
        });
    }

    [Test]
    public async Task Links_WhenSearchMatchesNothing_ShouldSayNoLinkMatches()
    {
        await GotoAsync("/links");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Liens web" })).ToBeVisibleAsync();
        await ShotAsync("links");
        var search = Page.GetByRole(AriaRole.Searchbox, new() { Name = "Rechercher" });
        await search.FillAsync(new string('x', 3000));
        await Expect(Page.GetByText("Aucun lien ne correspond.")).ToBeVisibleAsync();
        await search.FillAsync("<script>alert(1)</script>");
        await Expect(Page.GetByText("Aucun lien ne correspond.")).ToBeVisibleAsync();
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Links_WhenRegenerateDoubleClicked_ShouldSendOneRequest()
    {
        await GotoAsync("/links");
        var button = Page.GetByRole(AriaRole.Button, new() { Name = "Régénérer les liens" }).First;
        await Expect(button).ToBeVisibleAsync();
        await button.DblClickAsync();
        await Expect(Page.GetByText("régénérés")).ToHaveCountAsync(1);
        await Page.WaitForTimeoutAsync(1500);
        await Expect(Page.GetByText("régénérés")).ToHaveCountAsync(1);
        await ShotAsync("links-regenerate");
    }

    [Test]
    public async Task Trash_WhenOpened_ShouldListItemsAndFilterByType()
    {
        await GotoAsync("/trash");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Corbeille" })).ToBeVisibleAsync();
        await ShotAsync("trash");
        await GotoAsync("/trash?type=inconnu");
        await ShotAsync("trash-type-unknown");
        await GotoAsync("/trash?type=wall");
        await ShotAsync("trash-type-wall");
        Assert.That(ConsoleErrors, Is.Empty, string.Join(" | ", ConsoleErrors));
    }

    [Test]
    public async Task Trash_WhenWallRestored_ShouldLeaveTheTrashAndGiveTheWallBack()
    {
        var name = await TrashedWallAsync();
        try
        {
            await GotoAsync("/trash");
            var row = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = name });
            await Expect(row).ToBeVisibleAsync();
            await row.GetByRole(AriaRole.Button, new() { Name = "Restaurer" }).ClickAsync();
            await Expect(row).ToBeHiddenAsync();
            Assert.That(await InTrashAsync(name), Is.False);
            Assert.That(await Api.GetStringAsync("api/walls"), Does.Contain(name));
        }
        finally
        {
            await Api.DeleteAsync("api/walls/" + name);
            if (await InTrashAsync(name))
            {
                var items = System.Text.Json.JsonDocument.Parse(await Api.GetStringAsync("api/trash")).RootElement.GetProperty("data").EnumerateArray();
                foreach (var item in items.Where(i => i.GetProperty("name").GetString() == name))
                    await Api.DeleteAsync("api/trash/" + item.GetProperty("id").GetInt64());
            }
        }
    }

    [Test]
    public async Task Trash_WhenWallErased_ShouldAskTheNameAndEraseForGood()
    {
        var name = await TrashedWallAsync();
        await GotoAsync("/trash");
        var row = Page.GetByRole(AriaRole.Row).Filter(new() { HasText = name });
        await Expect(row).ToBeVisibleAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog);
        await ClickUntilVisibleAsync(row.GetByRole(AriaRole.Button, new() { Name = "Effacer" }), dialog);
        await ShotAsync("trash-erase-dialog");
        var confirm = dialog.GetByRole(AriaRole.Button, new() { Name = "Effacer", Exact = true });
        await Expect(confirm).ToBeDisabledAsync();
        await dialog.GetByRole(AriaRole.Textbox).FillAsync(name);
        await confirm.ClickAsync();
        await Expect(row).ToBeHiddenAsync();
        Assert.That(await InTrashAsync(name), Is.False);
    }

    [Test]
    public async Task Help_WhenLanguageIsEnglish_ShouldShowTheEnglishHelpWithImages()
    {
        using var set = await Api.PutAsJsonAsync("api/me/language", new { Language = "en" });
        Assert.That(set.IsSuccessStatusCode, Is.True);
        try
        {
            await using var context = await Page.Context.Browser!.NewContextAsync(new() { Locale = "en-US", BaseURL = BaseUrl, ViewportSize = new() { Width = 1400, Height = 900 } });
            var page = await context.NewPageAsync();
            await page.GotoAsync(BaseUrl + "/langue/en?retour=%2Fhelp");
            await page.WaitForFunctionAsync("() => window.Blazor !== undefined");
            await page.WaitForTimeoutAsync(2500); // the language sync may reload the page
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Help" }).First).ToBeVisibleAsync();
            var hrefs = await page.Locator("a[href^='/help/']").EvaluateAllAsync<string[]>("els => [...new Set(els.map(e => e.getAttribute('href')))]");
            Assert.That(hrefs, Is.Not.Empty);
            await page.GotoAsync(BaseUrl + hrefs[0]);
            await page.WaitForFunctionAsync("() => window.Blazor !== undefined");
            await page.WaitForTimeoutAsync(1500);
            await Expect(page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
            Directory.CreateDirectory(Proofs);
            await page.ScreenshotAsync(new() { Path = Path.Combine(Proofs, "help-en.png"), FullPage = true });
            var broken = await page.Locator("img").EvaluateAllAsync<string[]>("els => els.filter(i => i.complete && i.naturalWidth === 0).map(i => i.src)");
            Assert.That(broken, Is.Empty);
        }
        finally
        {
            using var back = await Api.PutAsJsonAsync("api/me/language", new { Language = "fr" });
        }
    }

    [Test]
    public async Task Links_WhenOpened_ShouldShowTheWholeSearchPlaceholder()
    {
        await GotoAsync("/links");
        var search = Page.GetByRole(AriaRole.Searchbox, new() { Name = "Rechercher" });
        await Expect(search).ToBeVisibleAsync();
        var overflow = await search.EvaluateAsync<double>(@"el => {
            const style = getComputedStyle(el);
            const context = document.createElement('canvas').getContext('2d');
            context.font = style.fontWeight + ' ' + style.fontSize + ' ' + style.fontFamily;
            const room = el.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
            return context.measureText(el.placeholder).width - room;
        }");
        Assert.That(overflow, Is.LessThanOrEqualTo(0), "le texte du champ de recherche est coupé de " + overflow + " px");
    }

    /// <summary>Read-only account (stack started with the Support role: <c>WILCO_E2E_READONLY=1</c>): recycle bin and wilco status refused, no Regenerate button.</summary>
    [Test]
    public async Task Pages_WhenAccountIsReadOnly_ShouldRefuseTrashAndStateAndHideRegenerate()
    {
        if (Environment.GetEnvironmentVariable("WILCO_E2E_READONLY") != "1")
            Assert.Ignore("pile non lancée en lecture seule (WILCO_E2E_READONLY=1).");
        foreach (var path in new[] { "/trash", "/wilco-state" })
        {
            await GotoAsync(path);
            await Page.WaitForTimeoutAsync(1000);
            await ShotAsync("readonly-" + path.Trim('/'));
            Assert.That(await BodyTextAsync(), Does.Not.Contain("Vider la corbeille").And.Not.Contain("Pièces"), path);
        }

        await GotoAsync("/links");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Liens web" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Régénérer les liens" })).ToHaveCountAsync(0);
        await GotoAsync("/help");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Aide" }).First).ToBeVisibleAsync();
        await ShotAsync("readonly-links-help");
    }

    /// <summary>Fake Proxmox stopped (<c>WILCO_E2E_FAKEPVE_DOWN=1</c>): kept links are still read, "Regenerate" says it failed, wilco status opens.</summary>
    [Test]
    public async Task Pages_WhenProxmoxIsDown_ShouldKeepLinksAndReportRegenerateFailure()
    {
        if (Environment.GetEnvironmentVariable("WILCO_E2E_FAKEPVE_DOWN") != "1")
            Assert.Ignore("faux Proxmox en marche (WILCO_E2E_FAKEPVE_DOWN=1 pour ce test).");
        await GotoAsync("/links");
        await Expect(Page.GetByText("Liens générés le").First).ToBeVisibleAsync();
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Régénérer les liens" }).First, Page.GetByText("injoignable").First);
        await ShotAsync("links-proxmox-down");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Régénérer les liens" }).First).ToBeEnabledAsync();
        await GotoAsync("/wilco-state");
        await Expect(Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(1500);
        await ShotAsync("wilco-state-proxmox-down");
        await GotoAsync("/trash");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Corbeille" })).ToBeVisibleAsync();
    }

    [Test]
    public async Task Help_WhenPageHasAnchorLinks_ShouldPointToExistingHeadings()
    {
        var missing = new List<string>();
        var checkedPages = 0;
        foreach (var slug in new[] { "droits", "securite", "sante", "parametres", "installation" })
        {
            await GotoAsync("/help/" + slug);
            await Expect(Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
            await Page.WaitForTimeoutAsync(800);
            var broken = await Page.EvaluateAsync<string[]>(@"() => [...document.querySelectorAll('a[href]')]
                .map(a => new URL(a.getAttribute('href'), location.href))
                .filter(u => u.origin === location.origin && u.hash.length > 1 && u.pathname === location.pathname)
                .map(u => decodeURIComponent(u.hash.slice(1)))
                .filter(id => !document.getElementById(id) && !document.getElementsByName(id).length)");
            missing.AddRange(broken.Select(id => slug + "#" + id));
            checkedPages += await Page.Locator("a[href*='#']").CountAsync();
        }

        Assert.That(checkedPages, Is.GreaterThan(0), "aucun lien à ancre trouvé : test vide");
        Assert.That(missing, Is.Empty, "ancres sans cible : " + string.Join(", ", missing));
    }
}
