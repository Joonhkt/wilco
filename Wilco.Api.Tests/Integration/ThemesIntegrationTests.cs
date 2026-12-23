using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Themes: a .zip checked then added, offered to all (list, catalog, logo served), chosen in My account, replaced;
///     the default theme cannot be deleted, the base theme never; once deleted, those who had chosen it go back to the default.
/// </summary>
[TestFixture]
public sealed class ThemesIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Themes_WhenAddedChosenReplacedAndDeleted_ShouldFollowEachStep()
    {
        var zip = BrandZip();

        var check = await SendAsync<ThemeCheckDto>(HttpMethod.Post, "/api/themes/check?fileName=acme-theme.zip", zip);
        var added = await SendAsync<ThemeDto>(HttpMethod.Post, "/api/themes?fileName=acme-theme.zip", zip);
        var twice = await RawAsync(HttpMethod.Post, "/api/themes?fileName=acme-theme.zip", zip);
        var catalog = await GetAsync<ThemeCatalogDto>("/api/themes/catalog");
        var logo = await GetAsync<ThemeFileDto>("/api/themes/acme/file?path=logo.svg");
        var outside = await _Client.GetAsync("/api/themes/acme/file?path=theme.json");
        var mine = await PutAsync<MyThemeDto>("/api/me/theme", new MyThemeRequest { Theme = "acme" });
        var preferences = await GetAsync<MyPreferencesDto>("/api/me/preferences");
        var list = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");
        var replaced = await SendAsync<ThemeDto>(HttpMethod.Put, "/api/themes/acme?fileName=v2.zip", zip);
        var builtIn = await _Client.DeleteAsync("/api/themes/wilco");
        var removed = await _Client.PutAsJsonAsync("/api/me/theme", new MyThemeRequest { Theme = "theme-retire" }, ApiFactory.Json);
        await PutAsync<SettingDto>("/api/settings/interface.theme", new SettingUpdateRequest { Value = "acme" });
        var isDefault = await _Client.DeleteAsync("/api/themes/acme");
        await _Client.DeleteAsync("/api/settings/interface.theme");
        var deleted = await _Client.DeleteAsync("/api/themes/acme");
        var after = await GetAsync<MyThemeDto>("/api/me/theme");

        Assert.Multiple(() =>
        {
            Assert.That(check.Valid, Is.True, check.Error);
            Assert.That(check.Lines.Select(l => l.Label), Is.EqualTo(new[] { "Couleurs", "Arrondi des fenêtres", "Logo", "Mouvement de l'indicateur de chargement", "Logo des mails", "Fonds" }));
            Assert.That(check.Spinner, Is.Null, "acme règle les jetons spinner-* : l'horizon de l'interface sert d'indicateur, sans image");
            Assert.That(added.Id, Is.EqualTo("acme"));
            Assert.That(twice.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(catalog.Default, Is.EqualTo(ThemeTokens.BaseId));
            Assert.That(catalog.Themes.Select(t => t.Id), Is.EqualTo(new[] { "wilco", "acme" }));
            Assert.That(logo.ContentType, Is.EqualTo("image/svg+xml"));
            Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(mine, Is.EqualTo(new MyThemeDto { Chosen = "acme", Default = "wilco", Effective = "acme" }));
            Assert.That((preferences.Theme, preferences.Language.Effective, preferences.DisplayScale.Effective), Is.EqualTo((mine, "fr", "medium")),
                "thème, langue et taille d'affichage en une lecture");
            Assert.That(list.Single(t => t.Id == "acme").Users, Is.EqualTo(1));
            Assert.That(list[^1].BuiltIn, Is.True);
            Assert.That(list[^1].Light.Tokens["primary"], Is.EqualTo("#BF551C"), "l'aperçu reprend les jetons du thème");
            Assert.That(list[^1].Light.Sober, Is.True, "bandeau pleine largeur de wilco");
            Assert.That(list.Single(t => t.Id == "acme").Dark.Tokens["bg-card"], Is.Not.Empty);
            Assert.That(replaced.Users, Is.EqualTo(1));
            Assert.That(builtIn.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "un thème qui n'existe pas ne se choisit pas");
            Assert.That(isDefault.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after, Is.EqualTo(new MyThemeDto { Chosen = null, Default = "wilco", Effective = "wilco" }));
        });
    }

    [Test]
    public async Task List_WhenSeveralThemesAdded_ShouldKeepTheFirstImportedFirstAndTheBuiltInsLast()
    {
        var first = Zip(("theme.json", """{"name":"Zeta","dark":{"primary":"#BF551C","bg-primary":"#121726","bg-card":"#1A2032","text-primary":"#F2F4F8","sidebar-bg":"#0A1422"},"light":{"primary":"#BF551C","bg-primary":"#EDEFF2","bg-card":"#FFFFFF","text-primary":"#0E1A2B","sidebar-bg":"#0E1A2B"}}"""));
        var second = Zip(("theme.json", """{"name":"Acme","dark":{"primary":"#BF551C","bg-primary":"#121726","bg-card":"#1A2032","text-primary":"#F2F4F8","sidebar-bg":"#0A1422"},"light":{"primary":"#BF551C","bg-primary":"#EDEFF2","bg-card":"#FFFFFF","text-primary":"#0E1A2B","sidebar-bg":"#0E1A2B"}}"""));
        await SendAsync<ThemeDto>(HttpMethod.Post, "/api/themes?fileName=zeta.zip", first);
        await SendAsync<ThemeDto>(HttpMethod.Post, "/api/themes?fileName=acme.zip", second);

        var list = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");
        await _Client.DeleteAsync("/api/themes/zeta");
        await _Client.DeleteAsync("/api/themes/acme");

        Assert.That(list.Select(t => t.Id), Is.EqualTo(new[] { "zeta", "acme", "wilco" }), "l'ordre d'import, pas l'ordre alphabétique");
    }

    [Test]
    public async Task Themes_WhenTheZipCarriesFonts_ShouldServeThemAndGiveThemBackInTheZip()
    {
        byte[] font = [.. "wOF2"u8, .. new byte[60]];
        var brand = Unzip(BrandZip());
        var theme = JsonNode.Parse(Encoding.UTF8.GetString(brand["theme.json"]))!.AsObject();
        theme["name"] = "Typo";
        theme["typography"] = new JsonObject
        {
            ["body"] = "'Exemple Sans', system-ui, sans-serif",
            ["fonts"] = new JsonArray(new JsonObject { ["family"] = "Exemple Sans", ["file"] = "fonts/exemple-400.woff2", ["weight"] = 400 })
        };
        brand["theme.json"] = Encoding.UTF8.GetBytes(theme.ToJsonString());
        brand["fonts/exemple-400.woff2"] = font;
        brand["fonts/LICENCE.txt"] = "licence"u8.ToArray();
        var zip = ZipBytes([.. brand.Select(f => (f.Key, f.Value))]);

        var added = await SendAsync<ThemeDto>(HttpMethod.Post, "/api/themes?fileName=typo.zip", zip);
        var served = await GetAsync<ThemeFileDto>("/api/themes/typo/file?path=fonts/exemple-400.woff2");
        var licence = await _Client.GetAsync("/api/themes/typo/file?path=fonts/LICENCE.txt");
        var download = await GetAsync<ThemeFileDto>("/api/themes/typo/zip");
        var list = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");
        await _Client.DeleteAsync("/api/themes/typo");

        Assert.Multiple(() =>
        {
            Assert.That(added.Typography!.Fonts.Single().File, Is.EqualTo("fonts/exemple-400.woff2"));
            Assert.That(served.ContentType, Is.EqualTo("font/woff2"));
            Assert.That(served.Content, Is.EqualTo(font));
            Assert.That(licence.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "la licence reste dans le .zip, jamais servie");
            Assert.That(Unzip(download.Content).Keys, Is.SupersetOf(new[] { "theme.json", "fonts/exemple-400.woff2", "fonts/LICENCE.txt" }));
            Assert.That(list.Single(t => t.Id == "typo").Typography!.Body, Is.EqualTo("'Exemple Sans', system-ui, sans-serif"));
            Assert.That(list.Single(t => t.Id == "wilco").Typography, Is.Null, "un thème sans typographie n'en reçoit pas");
        });
    }

    private static Dictionary<string, byte[]> Unzip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var input = e.Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        });
    }

    private static byte[] ZipBytes(params (string Name, byte[] Bytes)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }

        return stream.ToArray();
    }

    // Theme of a third-party brand ("Acme"): that of wilco (themes/wilco.zip) with a rounding, a set indicator (spinner-* tokens, motion),
    // a logo, a mail logo and backgrounds, so that each line of the check has something to display.
    private static byte[] BrandZip()
    {
        JsonObject theme;
        using (var source = ZipFile.OpenRead(Path.Combine(RepositoryRoot(), "themes", "wilco.zip")))
        using (var json = source.GetEntry("theme.json")!.Open())
            theme = JsonNode.Parse(json)!.AsObject();
        theme["name"] = "Acme";
        theme["radius"] = 18;
        theme.Remove("sober");
        foreach (var mode in new[] { "light", "dark" })
        {
            var tokens = theme[mode]!.AsObject();
            tokens["spinner-sky"] = "#BF551C";
            tokens["spinner-ground"] = "#8A3A12";
            tokens["spinner-marker"] = "#FFFFFF";
        }

        theme["spinnerMotion"] = "roll";
        theme["logo"] = "logo.svg";
        theme["logoMail"] = "logo-mail.png";
        theme["backgrounds"] = new JsonObject { ["login"] = "shapes", ["dashboard"] = "shapes" };
        (string Name, byte[] Bytes)[] files =
        [
            ("theme.json", Encoding.UTF8.GetBytes(theme.ToJsonString())),
            ("logo.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><circle cx="32" cy="32" r="28" fill="#BF551C"/></svg>""")),
            // 1 × 1 PNG: the mail logo is only checked by its extension and size.
            ("logo-mail.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="))
        ];
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in files)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }

        return stream.ToArray();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }

        return stream.ToArray();
    }

    private async Task<HttpResponseMessage> RawAsync(HttpMethod method, string url, byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await _Client.SendAsync(new HttpRequestMessage(method, url) { Content = content });
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, byte[] body)
    {
        var response = await RawAsync(method, url, body);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private async Task<T> PutAsync<T>(string url, object body)
    {
        var response = await _Client.PutAsJsonAsync(url, body);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }
}
