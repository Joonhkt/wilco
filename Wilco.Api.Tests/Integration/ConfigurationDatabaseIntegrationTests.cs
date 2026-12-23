using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Full database of Export / Import, on the API: encrypted, refused before any write if the file is more recent.</summary>
[TestFixture]
public sealed class ConfigurationDatabaseIntegrationTests
{
    private const string Password = "mot-de-passe-d-export";

    private static IDatabaseEngine Engine(byte[] dump)
    {
        var engine = Substitute.For<IDatabaseEngine>();
        engine.DumpAsync(Arg.Any<CancellationToken>()).Returns(dump);
        return engine;
    }

    private static byte[] Package(string version)
    {
        var salt = ConfigurationCipher.NewSalt();
        var cipher = ConfigurationCipher.Derive(Password, salt, 100_000);
        var manifest = new ConfigurationManifest
        {
            AppVersion = version, Secrets = ConfigurationSecrets.Encrypted, Salt = Convert.ToBase64String(salt), Iterations = 100_000,
            Check = cipher.NewCheck(), DatabaseBytes = 4
        };
        return ConfigurationPackage.Write(manifest, new Dictionary<string, JsonObject>(), cipher.EncryptBytes([1, 2, 3, 4]));
    }

    private static ConfigurationImportRequest Replace(byte[] content, string? code) => new()
    {
        ContentBase64 = Convert.ToBase64String(content), Password = Password, Database = true, ConfirmationCode = code
    };

    [Test]
    public async Task ExportAsync_WhenDatabaseIsChosen_ShouldRequireThePasswordAndNeverWriteTheDumpInClear()
    {
        var dump = Encoding.UTF8.GetBytes("PGDMP jeton-secret-en-base");
        await using var factory = new ApiFactory { DatabaseEngine = Engine(dump) };
        using var client = factory.CreateClient();

        var refused = await client.PostAsJsonAsync("/api/configuration/export",
            new ConfigurationExportRequest { Database = true, Secrets = ConfigurationSecrets.Excluded }, ApiFactory.Json);
        var response = await client.PostAsJsonAsync("/api/configuration/export",
            new ConfigurationExportRequest { Database = true, Secrets = ConfigurationSecrets.Encrypted, Password = Password }, ApiFactory.Json);
        var export = (await response.Content.ReadFromJsonAsync<ApiResponse<ConfigurationExportDto>>(ApiFactory.Json))!.Data!;
        var content = Convert.FromBase64String(export.ContentBase64);
        var package = ConfigurationPackage.Read(content, 1024 * 1024);
        var cipher = ConfigurationCipher.Derive(Password, Convert.FromBase64String(package.Manifest.Salt!), package.Manifest.Iterations);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "base sans mot de passe : refusée");
            Assert.That(package.Manifest.DatabaseBytes, Is.EqualTo(dump.Length));
            Assert.That(Encoding.Latin1.GetString(content), Does.Not.Contain("jeton-secret"));
            Assert.That(cipher.TryDecryptBytes(package.Database, out var plain) ? plain : null, Is.EqualTo(dump));
        });
    }

    [Test]
    public async Task ImportAsync_WhenFileIsFromANewerVersion_ShouldRefuseWithoutWritingAnything()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("99.0.0");

        var response = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, ConfigurationImportRules.ConfirmationCode(content)),
            ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(engine.ReceivedCalls(), Is.Empty, "ni sauvegarde, ni restauration, ni migration");
    }

    [Test]
    public async Task ImportAsync_WhenConfirmationCodeIsWrong_ShouldRefuseWithoutWritingAnything()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("0.1.0");

        var verify = await client.PostAsJsonAsync("/api/configuration/verifier", Replace(content, null), ApiFactory.Json);
        var report = (await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json))!.Data!;
        var response = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, "000000" == report.ConfirmationCode ? "111111" : "000000"),
            ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(report.ConfirmationCode, Is.EqualTo(ConfigurationImportRules.ConfirmationCode(content)));
            Assert.That(report.DatabaseBytes, Is.EqualTo(4));
            Assert.That(response.IsSuccessStatusCode, Is.False);
        });
        Assert.That(engine.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task ImportAsync_WhenDatabaseIsNotVerifiedFirst_ShouldRefuseEvenWithTheRightCode()
    {
        var engine = Engine([9]);
        await using var factory = new ApiFactory { DatabaseEngine = engine };
        using var client = factory.CreateClient();
        var content = Package("0.1.0");
        var code = ConfigurationImportRules.ConfirmationCode(content);

        var missing = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code), ApiFactory.Json);
        var wrong = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { VerificationToken = "0000" }, ApiFactory.Json);
        var verify = await client.PostAsJsonAsync("/api/configuration/verifier", Replace(content, null), ApiFactory.Json);
        var token = (await verify.Content.ReadFromJsonAsync<ApiResponse<ConfigurationImportReportDto>>(ApiFactory.Json))!.Data!.VerificationToken;
        var notDatabase = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { Database = false, VerificationToken = token }, ApiFactory.Json);
        var applied = await client.PostAsJsonAsync("/api/configuration/importer", Replace(content, code) with { VerificationToken = token }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "sans jeton : « Vérifiez d'abord le fichier »");
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "jeton d'une autre vérification");
            Assert.That(notDatabase.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "le jeton d'une base entière ne vaut pas pour l'autre option");
            Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.OK), "vérifiée puis confirmée : appliquée");
        });
        Assert.That(engine.ReceivedCalls().Count(), Is.GreaterThan(0), "restauration appelée une seule fois, après vérification");
    }
}
