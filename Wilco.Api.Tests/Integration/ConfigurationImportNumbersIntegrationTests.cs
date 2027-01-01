using System.Net;
using System.Net.Http.Json;
using Entities.Services;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Datacenters imported with their numbers: the next one added gets a number that nobody has.</summary>
[TestFixture]
public sealed class ConfigurationImportNumbersIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private Task<WilcoDbContext> DbAsync() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private async Task<T> PostAsync<T>(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await _Client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.That(response.StatusCode, Is.EqualTo(expected), path + " : " + await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    private Task<DatacenterDto> AddAsync(string name) =>
        PostAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter(name, DatacenterProtection.Test), HttpStatusCode.Created);

    private async Task<int> NumberAsync(string id)
    {
        await using var db = await DbAsync();
        return await db.Endpoints.Where(e => e.Id == id).Select(e => e.Number).SingleAsync();
    }

    /// <summary>A new wilco that receives the file of another one; the imported number is not given again, even once its datacenter is gone.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Add_WhenTheDatacentersCameFromAFile_ShouldGiveTheNextNumber(bool deletedSince)
    {
        var first = await AddAsync("Venu du fichier");
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Datacenters], Secrets = ConfigurationSecrets.Excluded });
        await using (var db = await DbAsync())
        {
            await DeleteAllAsync(db);
            await db.OperationCounters.ExecuteDeleteAsync();
        }

        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Datacenters] = ConfigurationImportMode.Merge }
        };
        var check = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = check.VerificationToken });
        var imported = await NumberAsync(first.Id);
        if (deletedSince)
        {
            await using var db = await DbAsync();
            await DeleteAllAsync(db);
        }

        var added = await AddAsync("Ajouté ensuite");

        Assert.That(await NumberAsync(added.Id), Is.EqualTo(imported + 1));
    }

    /// <summary>The number of the file belongs to another datacenter here: a free one is given, said before the import, and it stays at the next import of the same file.</summary>
    [TestCase(ConfigurationImportMode.Merge)]
    [TestCase(ConfigurationImportMode.Replace)]
    public async Task Import_WhenItsNumberIsTakenHere_ShouldGiveAFreeOneAndSayIt(ConfigurationImportMode mode)
    {
        var (first, second) = (await AddAsync("Venu du fichier"), await AddAsync("Second du fichier"));
        var export = await PostAsync<ConfigurationExportDto>("/api/configuration/export",
            new ConfigurationExportRequest { Parts = [ConfigurationParts.Datacenters], Secrets = ConfigurationSecrets.Excluded });
        await using (var db = await DbAsync())
        {
            await DeleteAllAsync(db);
            await db.OperationCounters.ExecuteDeleteAsync();
        }

        var here = await AddAsync("Déjà ici");
        Assert.That((await NumberAsync(here.Id), first.Name), Is.EqualTo((1, "Venu du fichier")));

        var part = await ImportAsync(export, mode);
        await using (var db = await DbAsync())
        {
            var numbers = await db.Endpoints.ToDictionaryAsync(e => e.Id, e => e.Number);
            if (mode == ConfigurationImportMode.Replace)
            {
                // The one here leaves: its number is free for the file.
                Assert.That(numbers, Is.EquivalentTo(new Dictionary<string, int> { [first.Id] = 1, [second.Id] = 2 }));
                Assert.That(part.Warnings, Has.None.Contains("numéro"));
                return;
            }

            Assert.That(numbers, Is.EquivalentTo(new Dictionary<string, int> { [here.Id] = 1, [second.Id] = 2, [first.Id] = 3 }));
        }

        Assert.That(part.Warnings, Has.One.Contains("Venu du fichier").And.Contains("numéro 1").And.Contains("numéro 3"));
        var again = await ImportAsync(export, mode);
        Assert.Multiple(async () =>
        {
            Assert.That((again.Diff.Unchanged, again.Diff.Replaced, again.Diff.Added), Is.EqualTo((2, 0, 0)), "le même fichier ne change plus rien");
            Assert.That(await NumberAsync(first.Id), Is.EqualTo(3));
            Assert.That(await NumberAsync((await AddAsync("Ajouté ensuite")).Id), Is.EqualTo(4));
        });
    }

    /// <summary>With what "Delete" takes along: the wait for the agreement of a person.</summary>
    private static async Task DeleteAllAsync(WilcoDbContext db)
    {
        foreach (var id in await db.Endpoints.Select(e => e.Id).ToListAsync())
            await db.EndAutomaticWaitAsync(id, CancellationToken.None);
        await db.Endpoints.ExecuteDeleteAsync();
    }

    /// <summary>Checked, then applied: the datacenters part as the check announced it.</summary>
    private async Task<ConfigurationPartReportDto> ImportAsync(ConfigurationExportDto export, ConfigurationImportMode mode)
    {
        var request = new ConfigurationImportRequest
        {
            ContentBase64 = export.ContentBase64, Modes = new Dictionary<string, ConfigurationImportMode> { [ConfigurationParts.Datacenters] = mode }
        };
        var check = await PostAsync<ConfigurationImportReportDto>("/api/configuration/verifier", request);
        await PostAsync<ConfigurationImportReportDto>("/api/configuration/importer", request with { VerificationToken = check.VerificationToken });
        return check.Parts.Single();
    }

    /// <summary>An import made by an older version left the counter behind: adding works again without any repair.</summary>
    [Test]
    public async Task Add_WhenTheCounterIsBehindTheNumbersAlreadyGiven_ShouldCatchUp()
    {
        var first = await AddAsync("Déjà là");
        await using (var db = await DbAsync())
            await db.OperationCounters.ExecuteDeleteAsync();

        var added = await AddAsync("Ajouté ensuite");

        Assert.That(await NumberAsync(added.Id), Is.EqualTo(await NumberAsync(first.Id) + 1));
    }
}
