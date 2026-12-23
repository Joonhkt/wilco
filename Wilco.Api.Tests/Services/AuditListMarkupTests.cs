namespace Wilco.Api.Tests.Services;

/// <summary>Audit log, page markup: guards read in the source.</summary>
[TestFixture]
public sealed class AuditListMarkupTests
{
    // Double click on "Export CSV": two files and two "export" lines in the log.
    [Test]
    public void ExportCsv_WhenClickedTwice_ShouldRunOnlyOnce()
    {
        var page = Read("Wilco.Web", "Pages", "Audit", "AuditList.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("@onclick=\"ExportCsvAsync\" disabled=\"@(_Loading || _Exporting)\""), "bouton grisé pendant l'export");
            Assert.That(page, Does.Match(@"private async Task ExportCsvAsync\(\)\s*\{\s*if \(_Exporting\)\s*return;\s*_Exporting = true;\s*try"),
                "un second clic pendant l'export ne fait rien");
            Assert.That(page, Does.Match(@"finally\s*\{\s*_Exporting = false;\s*\}"), "le bouton revient même après une erreur");
        });
    }

    // Double click on "Load more": the same page read twice, 64 duplicate lines.
    [Test]
    public void LoadMore_WhenClickedTwice_ShouldReadThePageOnlyOnce()
    {
        var page = Read("Wilco.Web", "Pages", "Audit", "AuditList.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Match(@"private async Task LoadMoreAsync\(\)\s*\{\s*if \(_Loading\)\s*return;\s*await LoadPageAsync\(_NextCursor, _Requests\.Current\);"),
                "un second clic pendant la lecture ne fait rien");
            Assert.That(page, Does.Match(@"_Loading = true;\s*var response = await _Api\.GetAuditAsync\(query\);"), "la lecture se marque avant d'attendre l'API");
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).ReplaceLineEndings("\n");
}
