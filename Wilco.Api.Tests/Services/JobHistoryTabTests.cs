using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Job history: the export never gives a truncated file, and a stale response does not overwrite the list.</summary>
[TestFixture]
public sealed class JobHistoryTabTests
{
    private static JobSummaryDto Job(string id) => new() { Id = id, Tool = "maintenance", Title = id, DatacenterId = "dc1", DatacenterName = "Metz", RequestedBy = "alice@example.com" };

    [Test]
    public async Task ExportCsvEnEchecNeProduitPasUnFichierTronque()
    {
        var failing = await JobHistoryExport.AllAsync(page => Task.FromResult(page == 1
            ? ApiResponse<JobPage>.Ok(new JobPage { Items = [Job("a"), Job("b")], Total = 3, PageSize = 2 })
            : ApiResponse<JobPage>.Fail("UNAVAILABLE", "API en redémarrage")));
        var complete = await JobHistoryExport.AllAsync(page => Task.FromResult(ApiResponse<JobPage>.Ok(page == 1
            ? new JobPage { Items = [Job("a"), Job("b")], Total = 3, PageSize = 2 }
            : new JobPage { Items = [Job("c")], Total = 3, PageSize = 2 })));

        Assert.Multiple(() =>
        {
            Assert.That(failing.Rows, Is.Null, "une page en échec : pas de lignes, donc pas de fichier");
            Assert.That(failing.Error?.Message, Is.EqualTo("API en redémarrage"));
            Assert.That(complete.Rows!.Select(j => j.Id), Is.EqualTo(new[] { "a", "b", "c" }));
            Assert.That(complete.Error, Is.Null);
        });
    }

    [Test]
    public void ReponsePerimeeNEcrasePasLaListe()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tasks", "JobHistoryTab.razor"));
        var load = markup[markup.IndexOf("private async Task LoadAsync()", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("private async Task ReloadAsync()", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(load, Does.Contain("_Reads.Next()"), "chaque relecture prend un numéro");
            Assert.That(load.IndexOf("_Reads.IsCurrent(read)", StringComparison.Ordinal), Is.LessThan(load.IndexOf("_Counts = totals;", StringComparison.Ordinal)),
                "la réponse périmée est écartée avant d'écrire la liste et les compteurs");
        });
    }
}
