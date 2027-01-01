using System.Net.Http.Json;
using Entities.Models;
using Entities.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wilco.Api.Data;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Connector vault end to end on PostgreSQL: token of an access point stored in the vault, empty column,
///     single and idempotent transfer of the tokens of an earlier database, rollback to the database, erasure with the datacenter.
/// </summary>
[TestFixture]
public sealed class CoffreIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private ICoffreSecrets Coffre => _Factory.Services.GetRequiredService<ICoffreSecrets>();
    private CoffreTransfert Transfert => _Factory.Services.GetRequiredService<CoffreTransfert>();

    [Test]
    public async Task Create_WhenDatacenterSaved_ShouldKeepTokenInVaultOnlyAndNeverInTheResponse()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("Coffre " + Guid.NewGuid().ToString("N")[..6]));
        var json = await response.Content.ReadAsStringAsync();
        var dc = System.Text.Json.JsonSerializer.Deserialize<ApiResponse<DatacenterDto>>(json, ApiFactory.Json)!.Data!;

        var colonne = await ColonneAsync(dc.Id);
        var record = await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(dc.Id, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(colonne, Is.Empty, "aucun secret dans la base du cœur");
            Assert.That(Coffre.Lire(CleSecret.DuPointAcces(dc.Id)), Is.EqualTo(ApiFactory.FakeSecret));
            Assert.That(record!.TokenSecret, Is.EqualTo(ApiFactory.FakeSecret), "le connecteur reçoit le jeton du coffre");
            Assert.That(json, Does.Not.Contain(ApiFactory.FakeSecret));
            Assert.That(dc.HasTokenSecret, Is.True);
        });
    }

    [Test]
    public async Task Transferer_WhenColumnHoldsALegacySecret_ShouldMoveItToVaultEmptyTheColumnAndBeIdempotent()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        const string Ancien = "aaaaaaaa-0000-0000-0000-000000000020";
        await EcrireColonneAsync(dc.Id, _Factory.Services.GetRequiredService<IEncryptionService>().Encrypt(Ancien)!);

        var lu = (await _Factory.Services.GetRequiredService<IDatacenterRepository>().GetAsync(dc.Id, CancellationToken.None))!.TokenSecret;
        var premier = await Transfert.TransfererAsync(CancellationToken.None);
        var second = await Transfert.TransfererAsync(CancellationToken.None);
        var apres = await ColonneAsync(dc.Id);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var remplies = await db.Endpoints.CountAsync(e => e.TokenSecret != "");

        Assert.Multiple(() =>
        {
            Assert.That(lu, Is.EqualTo(Ancien), "avant le transfert, la colonne d'une base d'avant l'emporte");
            Assert.That(premier, Is.GreaterThanOrEqualTo(1));
            Assert.That(second, Is.Zero, "rien à refaire au démarrage suivant");
            Assert.That(apres, Is.Empty);
            Assert.That(Coffre.Lire(CleSecret.DuPointAcces(dc.Id)), Is.EqualTo(Ancien));
            Assert.That(remplies, Is.Zero, "aucune colonne de jeton remplie");
        });
    }

    /// <summary>A filled column wins over the vault, but not without a word: the log names the secret it replaces, never its value.</summary>
    [TestCase("bbbbbbbb-0000-0000-0000-000000000020", 1)]
    [TestCase(ApiFactory.FakeSecret, 0)]
    public async Task Transferer_WhenTheVaultHoldsAnotherSecret_ShouldNameItInTheLog(string column, int said)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var encryption = _Factory.Services.GetRequiredService<IEncryptionService>();
        await EcrireColonneAsync(dc.Id, encryption.Encrypt(column)!);
        var lines = new List<string>();

        await new CoffreTransfert(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), encryption, Coffre, new Lines(lines)).TransfererAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(lines.Count(l => l.Contains(CleSecret.DuPointAcces(dc.Id).ToString()!, StringComparison.Ordinal)), Is.EqualTo(said), string.Join('\n', lines));
            Assert.That(lines, Has.None.Contains(column).And.None.Contains(ApiFactory.FakeSecret));
            Assert.That(Coffre.Lire(CleSecret.DuPointAcces(dc.Id)), Is.EqualTo(column));
        });
    }

    private sealed class Lines(List<string> lines) : ILogger<CoffreTransfert>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }

    [Test]
    public async Task RetourBase_WhenVaultHoldsTheToken_ShouldWriteItBackEncryptedThenTransferEmptiesItAgain()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);
        var encryption = _Factory.Services.GetRequiredService<IEncryptionService>();

        var copies = await Transfert.RetourBaseAsync(CancellationToken.None);
        var colonne = await ColonneAsync(dc.Id);
        await Transfert.TransfererAsync(CancellationToken.None);
        var apres = await ColonneAsync(dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(copies, Is.GreaterThanOrEqualTo(1));
            Assert.That(encryption.IsEncrypted(colonne), Is.True, "une version d'avant relit sa colonne chiffrée par la clé maîtresse");
            Assert.That(encryption.Decrypt(colonne), Is.EqualTo(ApiFactory.FakeSecret));
            Assert.That(Coffre.Lire(CleSecret.DuPointAcces(dc.Id)), Is.EqualTo(ApiFactory.FakeSecret), "le coffre garde le jeton");
            Assert.That(apres, Is.Empty);
        });
    }

    [Test]
    public async Task Delete_WhenDatacenterRemoved_ShouldEraseItsTokenFromTheVault()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var deleted = await _Factory.Services.GetRequiredService<IDatacenterRepository>().DeleteAsync(dc.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.True);
            Assert.That(Coffre.Lire(CleSecret.DuPointAcces(dc.Id)), Is.Null);
        });
    }

    private async Task<string> ColonneAsync(string id)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        return await db.Endpoints.Where(e => e.Id == id).Select(e => e.TokenSecret).SingleAsync();
    }

    private async Task EcrireColonneAsync(string id, string valeur)
    {
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.Endpoints.Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.TokenSecret, valeur));
    }
}
