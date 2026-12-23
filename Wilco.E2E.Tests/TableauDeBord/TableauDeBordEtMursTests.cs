using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Wilco.E2E.Tests.TableauDeBord;

/// <summary>
///     Dashboard and walls on the local stack: home page without error nor horizontal scrolling (light, dark, 1400 and 1920 px), a wall created,
///     shared by a display link read on /tv, then revoked (the TV refuses), an unreadable link token (message, no blank screen).
/// </summary>
[TestFixture]
public sealed class TableauDeBordEtMursTests : Support.E2EPageTest
{
    [TestCase(1400, 900, false)]
    [TestCase(1920, 1080, false)]
    [TestCase(1400, 900, true)]
    public async Task Accueil_WhenOpened_ShouldRenderWithoutErrorOrHorizontalScroll(int width, int height, bool dark)
    {
        await Page.SetViewportSizeAsync(width, height);
        await Page.EmulateMediaAsync(new() { ColorScheme = dark ? ColorScheme.Dark : ColorScheme.Light });
        await GotoAsync("/");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Tableau de bord");
        await Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<bool>("document.documentElement.scrollWidth > document.documentElement.clientWidth"), Is.False, "pas de défilement horizontal");
        Assert.That(ConsoleErrors, Is.Empty);
    }

    [Test]
    public async Task Accueil_WhenTilesAreListed_ShouldGiveEveryTileOfAGridTheSameSize()
    {
        await GotoAsync("/");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("Tableau de bord");
        var sizes = await Page.EvaluateAsync<string[]>(@"() => [...document.querySelectorAll('.tile-grid, .tile-grid-s')]
            .map(g => [...new Set([...g.children].map(c => Math.round(c.getBoundingClientRect().width) + 'x' + Math.round(c.getBoundingClientRect().height)))].join('|'))");
        Assert.That(sizes.All(s => !s.Contains('|', StringComparison.Ordinal)), Is.True, string.Join(" ; ", sizes));
    }

    [Test]
    public async Task Mur_WhenCreatedSharedAndRevoked_ShouldBeServedOnTvThenRefused()
    {
        var name = "q13-" + Guid.NewGuid().ToString("N")[..8];
        await GotoAsync("/reports/walls");
        await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Nouveau mur" }), Page.GetByLabel("Titre du mur"));
        await Page.GetByLabel("Titre du mur").FillAsync(name);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Créer" }).ClickAsync();
        await Page.WaitForURLAsync(u => u.Contains("/reports/walls/" + name, StringComparison.Ordinal), new() { Timeout = 15000 });
        try
        {
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Partager" }), Page.GetByRole(AriaRole.Dialog));
            var dialog = Page.GetByRole(AriaRole.Dialog);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Nouveau lien" }).ClickAsync();
            var url = await dialog.Locator(".ws-url").First.InnerTextAsync();
            Assert.That(url, Does.Contain("/tv#wtv_"));
            await Expect(dialog).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"expire le \d{2}/\d{2}/\d{4}"));
            var tv = await Page.Context.NewPageAsync();
            await tv.GotoAsync(url);
            await Expect(tv.Locator("#tv-wall")).ToContainTextAsync(name);
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Révoquer" }).First.ClickAsync();
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Confirmer la révocation" }).ClickAsync();
            await Expect(dialog.GetByText("Aucun lien actif")).ToBeVisibleAsync();
            await tv.ReloadAsync();
            await Expect(tv.GetByText("n'est plus valide")).ToBeVisibleAsync();
        }
        finally
        {
            using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5078/") };
            await http.DeleteAsync("api/walls/" + name);
        }
    }

    [TestCase("/tv#%E")]
    [TestCase("/tv#wtv_inconnu")]
    [TestCase("/tv")]
    public async Task Tv_WhenTheLinkIsUnreadableOrUnknown_ShouldSayItIsNoLongerValid(string path)
    {
        await Page.GotoAsync(BaseUrl + path);
        await Expect(Page.GetByText("n'est plus valide")).ToBeVisibleAsync();
    }

    [Test]
    public async Task Editeur_WhenSearchingInTheGalleryAfterAChosenCategory_ShouldListTheMatchingBlocksOfAnyCategory()
    {
        var name = "q13-" + Guid.NewGuid().ToString("N")[..8];
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5078/") };
        var created = await http.PostAsJsonAsync("api/walls", new { name, title = name, blocks = Array.Empty<object>() });
        Assert.That(created.IsSuccessStatusCode, Is.True);
        try
        {
            await GotoAsync("/reports/walls/" + name);
            var gallery = Page.GetByRole(AriaRole.Region, new() { Name = "Ajouter un bloc" });
            await ClickUntilVisibleAsync(Page.GetByRole(AriaRole.Button, new() { Name = "Ajouter un bloc" }).First, gallery);
            await gallery.GetByRole(AriaRole.Group, new() { Name = "Catégories" }).GetByRole(AriaRole.Button).Nth(1).ClickAsync();
            await gallery.GetByRole(AriaRole.Searchbox, new() { Name = "Chercher un bloc" }).FillAsync("Ceph");
            await Expect(gallery.GetByRole(AriaRole.Button).Filter(new() { HasText = "Ceph" }).First).ToBeVisibleAsync();
        }
        finally
        {
            await http.DeleteAsync("api/walls/" + name);
        }
    }

    [Test]
    public async Task Accueil_WhenEditingThenCancelling_ShouldOpenTheWidgetToolbarThenCloseIt()
    {
        await GotoAsync("/");
        var pencil = Page.GetByRole(AriaRole.Button, new() { Name = "Modifier le dashboard" }).First;
        await ClickUntilVisibleAsync(pencil, Page.GetByRole(AriaRole.Button, new() { Name = "Ajouter un widget" }));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Annuler" }).First.ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Ajouter un widget" })).ToBeHiddenAsync();
        await Expect(Page.GetByText("Ma mise en page", new() { Exact = true }).First).ToBeVisibleAsync();
    }
}
