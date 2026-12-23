using System.IO.Compression;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Shipped themes: a shipped .zip absent from the database is imported at startup; a database copy of another version is replaced
///     (people's choices, default theme kept), the same version is not touched, neither is a theme not shipped, a refused .zip
///     prevents neither startup nor the others.
/// </summary>
[TestFixture]
public sealed class ThemeShippedIntegrationTests
{
    private string _Shipped = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Shipped = Path.Combine(Path.GetTempPath(), "wilco-shipped-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_Shipped);
        File.WriteAllBytes(Path.Combine(_Shipped, "zeta.zip"), ThemeZip("Zeta", "#BF551C"));
        File.WriteAllBytes(Path.Combine(_Shipped, "evil.zip"), Zip(("theme.json", "{}"), ("evil.js", "alert(1)")));
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:ShippedThemesDirectory"] = _Shipped });
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        Directory.Delete(_Shipped, true);
    }

    [Test]
    public async Task Shipped_WhenAbsentThenOutdatedThenSame_ShouldImportReplaceThenLeaveAlone()
    {
        var atStart = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");

        // Old copy in the database, chosen by the person, default theme, and a theme not shipped alongside.
        var old = ThemeZip("Zeta", "#CC5D22");
        await SendAsync(HttpMethod.Put, "/api/themes/zeta?fileName=old.zip", old);
        var other = ThemeZip("Acme", "#118833");
        await SendAsync(HttpMethod.Post, "/api/themes?fileName=acme.zip", other);
        await _Client.PutAsJsonAsync("/api/me/theme", new MyThemeRequest { Theme = "zeta" }, ApiFactory.Json);
        await _Client.PutAsJsonAsync("/api/settings/interface.theme", new SettingUpdateRequest { Value = "zeta" }, ApiFactory.Json);
        var before = await VersionsAsync();

        var replaced = await SyncAsync();
        var after = await VersionsAsync();
        var mine = await GetAsync<MyThemeDto>("/api/me/theme");
        var again = await SyncAsync();
        var afterAgain = await VersionsAsync();
        var audit = await _Client.GetStringAsync("/api/audit?pageSize=200");

        await _Client.DeleteAsync("/api/settings/interface.theme");
        await _Client.DeleteAsync("/api/themes/zeta");
        await _Client.DeleteAsync("/api/themes/acme");

        Assert.Multiple(() =>
        {
            Assert.That(atStart.Select(t => t.Id), Is.EqualTo(new[] { "zeta", "wilco" }), "importé au démarrage ; le .zip refusé n'a rien empêché");
            Assert.That(replaced, Is.EqualTo(new[] { "zeta" }));
            Assert.That(after["zeta"], Is.Not.EqualTo(before["zeta"]), "la copie ancienne est remplacée par la version livrée");
            Assert.That(after["acme"], Is.EqualTo(before["acme"]), "un thème non livré n'est pas touché");
            Assert.That(mine.Chosen, Is.EqualTo("zeta"), "le choix de la personne est gardé");
            Assert.That(again, Is.Empty, "même empreinte : rien");
            Assert.That(afterAgain, Is.EqualTo(after));
            Assert.That(audit, Does.Contain("Thème livré mis à jour : Zeta"));
        });
    }

    private async Task<IReadOnlyList<string>> SyncAsync() =>
        await _Factory.Services.GetServices<IHostedService>().OfType<ShippedThemeService>().Single().SyncAsync(CancellationToken.None);

    private async Task<Dictionary<string, string>> VersionsAsync() =>
        (await _Factory.Services.GetRequiredService<IThemeService>().VersionsAsync(CancellationToken.None)).ToDictionary(p => p.Key, p => p.Value);

    private async Task SendAsync(HttpMethod method, string url, byte[] body)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
        var response = await _Client.SendAsync(new HttpRequestMessage(method, url) { Content = content });
        response.EnsureSuccessStatusCode();
    }

    private async Task<T> GetAsync<T>(string url) => (await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json))!.Data!;

    private static byte[] ThemeZip(string name, string primary) => Zip(("theme.json",
        $$$"""{"name":"{{{name}}}","dark":{"primary":"{{{primary}}}","bg-primary":"#121726","bg-card":"#1A2032","text-primary":"#F2F4F8","sidebar-bg":"#0A1422"},"light":{"primary":"{{{primary}}}","bg-primary":"#EDEFF2","bg-card":"#FFFFFF","text-primary":"#0E1A2B","sidebar-bg":"#0E1A2B"}}"""));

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
}
