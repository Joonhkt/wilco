using System.IO.Compression;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Theme folder: a .zip dropped before startup is imported on its own; "Reread the folder" imports a new drop,
///     does not re-import the same .zip, replaces with a new version and reports a refused .zip with its reason.
/// </summary>
[TestFixture]
public sealed class ThemeFolderIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private string _Folder = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Folder = Path.Combine(_Factory.DataDirectory, "themes");
        Directory.CreateDirectory(_Folder);
        File.WriteAllBytes(Path.Combine(_Folder, "zeta.zip"), ThemeZip("Zeta", "#BF551C"));
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Folder_WhenZipDroppedBeforeStartThenAfterThenNewVersionThenRefused_ShouldFollowEachReading()
    {
        var atStart = await GetAsync<ThemeFolderStatusDto>("/api/themes/folder");
        var themesAtStart = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");

        File.WriteAllBytes(Path.Combine(_Folder, "acme.zip"), ThemeZip("Acme", "#CC5D22"));
        var first = await ScanAsync();
        var second = await ScanAsync();

        File.WriteAllBytes(Path.Combine(_Folder, "acme.zip"), ThemeZip("Acme", "#118833"));
        var upgraded = await ScanAsync();
        var upgradedTheme = (await GetAsync<ThemeCatalogDto>("/api/themes/catalog")).Themes.Single(t => t.Id == "acme");

        File.WriteAllBytes(Path.Combine(_Folder, "evil.zip"), Zip(("theme.json", "{}"), ("evil.js", "alert(1)")));
        File.WriteAllText(Path.Combine(_Folder, "notes.txt"), "pas un thème");
        var refused = await ScanAsync();
        var list = await GetAsync<IReadOnlyList<ThemeDto>>("/api/themes");
        await _Client.DeleteAsync("/api/themes/acme");
        await _Client.DeleteAsync("/api/themes/zeta");

        Assert.Multiple(() =>
        {
            Assert.That(atStart.ScannedAt, Is.Not.Null, "lu au démarrage");
            Assert.That(atStart.Folder, Is.EqualTo(Path.GetFullPath(_Folder)));
            Assert.That(atStart.Items.Single().Action, Is.EqualTo(ThemeFolderAction.Add));
            Assert.That(themesAtStart.Select(t => t.Id), Is.EqualTo(new[] { "zeta", "wilco" }));
            Assert.That(themesAtStart[0].ImportedBy, Is.Not.Null.And.Not.Contain("@"), "importé par le dossier, pas par une personne");
            Assert.That(Actions(first), Is.EqualTo(new[] { ("acme.zip", ThemeFolderAction.Add), ("zeta.zip", ThemeFolderAction.Keep) }));
            Assert.That(Actions(second), Is.EqualTo(new[] { ("acme.zip", ThemeFolderAction.Keep), ("zeta.zip", ThemeFolderAction.Keep) }), "même empreinte : pas réimporté");
            Assert.That(Actions(upgraded), Is.EqualTo(new[] { ("acme.zip", ThemeFolderAction.Replace), ("zeta.zip", ThemeFolderAction.Keep) }));
            Assert.That(upgradedTheme.Manifest.Light["primary"], Is.EqualTo("#118833"), "la nouvelle version est servie");
            Assert.That(refused.Items.Single(i => i.FileName == "evil.zip").Reason, Does.Contain("evil.js"));
            Assert.That(refused.Items.Select(i => i.FileName), Does.Not.Contain("notes.txt"));
            Assert.That(refused.Refused, Is.EqualTo(1));
            Assert.That(list.Select(t => t.Id), Does.Not.Contain("evil"));
        });
    }

    private static (string, ThemeFolderAction)[] Actions(ThemeFolderStatusDto status) => status.Items.Select(i => (i.FileName, i.Action)).ToArray();

    private async Task<ThemeFolderStatusDto> ScanAsync()
    {
        var response = await _Client.PostAsync("/api/themes/folder/scan", null);
        return (await response.Content.ReadFromJsonAsync<ApiResponse<ThemeFolderStatusDto>>(ApiFactory.Json))!.Data!;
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
