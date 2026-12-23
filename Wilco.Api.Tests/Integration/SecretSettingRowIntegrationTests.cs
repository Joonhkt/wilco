using Entities.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>A secret setting (Loki) or the AI key whose stored value is damaged reads as "unreadable", never as a server error.</summary>
[TestFixture]
public sealed class SecretSettingRowIntegrationTests
{
    // Sealed prefix, valid base64, but too short to carry a vector and a tag.
    private const string Corrupted = "ENC:AAAA";

    [Test]
    public async Task Read_WhenCorrupted_ShouldReturnUnreadable()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        await Seed(factory, SecretsIntegrations.LokiRow);
        await Seed(factory, AiKeyStore.RowKey);
        // The store may have kept "no key" at startup: it reads again the database written directly.
        factory.Services.GetRequiredService<IAiKeyStore>().Forget();

        var loki = await factory.Services.GetRequiredService<ILokiCredentialStore>().GetAsync(CancellationToken.None);
        var ai = await factory.Services.GetRequiredService<IAiKeyStore>().GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(factory.Services.GetRequiredService<IEncryptionService>().IsEncrypted(Corrupted), Is.True);
            Assert.That(loki, Is.Null, "identifiant de Loki illisible : ignoré");
            Assert.That(ai, Is.Null, "clé IA illisible : ignorée");
        });
    }

    private static async Task Seed(ApiFactory factory, string key)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
        db.AppSettings.Add(new SettingRow { Key = key, Value = Corrupted, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "t" });
        await db.SaveChangesAsync();
    }
}
