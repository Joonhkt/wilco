using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>AI key kept in memory: a forget (database replaced by an import) never lets a half-replaced state be seen.</summary>
[TestFixture]
public sealed class AiKeyStoreIntegrationTests
{
    [Test]
    public async Task Forget_ConcurrentGet_NeverReturnsOldKeyAfterForget()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<IAiKeyStore>();
        await store.SetAsync("sk-ant-cle-presente", AppUser.System, CancellationToken.None);
        var stop = false;
        var wrong = new System.Collections.Concurrent.ConcurrentBag<string?>();
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (!Volatile.Read(ref stop))
            {
                var seen = await store.GetAsync(CancellationToken.None);
                if (seen is not "sk-ant-cle-presente")
                    wrong.Add(seen ?? "(absente)");
            }
        })).ToList();

        for (var i = 0; i < 20_000; i++)
        {
            await store.GetAsync(CancellationToken.None);
            store.Forget();
        }

        Volatile.Write(ref stop, true);
        await Task.WhenAll(readers);

        Assert.That(wrong, Is.Empty, "la clé est en base : un lecteur ne la voit jamais absente pendant un oubli");
    }

    [Test]
    public async Task Forget_DuringARead_ShouldNotKeepTheKeyReadBeforeIt()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var secrets = factory.Services.GetRequiredService<SecretsIntegrations>();
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            await db.AppSettings.Where(s => s.Key == AiKeyStore.RowKey).ExecuteDeleteAsync();
            db.AppSettings.Add(new SettingRow { Key = AiKeyStore.RowKey, Value = secrets.Ranger(SecretsIntegrations.Ia, AiKeyStore.RowKey, "ancienne-cle"), UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "t" });
            await db.SaveChangesAsync();
        }

        AiKeyStore? store = null;
        var forgetOnce = new ForgettingFactory(contexts, () => store!.Forget());
        store = new AiKeyStore(forgetOnce, secrets, TimeProvider.System, NullLogger<AiKeyStore>.Instance);
        var duringTheImport = await store.GetAsync(CancellationToken.None);
        secrets.Ranger(SecretsIntegrations.Ia, AiKeyStore.RowKey, "nouvelle-cle");
        var afterTheImport = await store.GetAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(duringTheImport, Is.EqualTo("ancienne-cle"));
            Assert.That(afterTheImport, Is.EqualTo("nouvelle-cle"), "l'oubli arrivé pendant la lecture n'est pas effacé par elle");
        });
    }

    // Triggers the forget only once, when the database read opens.
    private sealed class ForgettingFactory(IDbContextFactory<WilcoDbContext> inner, Action onFirstCreate) : IDbContextFactory<WilcoDbContext>
    {
        private int _Done;

        public WilcoDbContext CreateDbContext() => inner.CreateDbContext();

        public async Task<WilcoDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            var db = await inner.CreateDbContextAsync(cancellationToken);
            if (Interlocked.Exchange(ref _Done, 1) == 0)
                onFirstCreate();
            return db;
        }
    }
}
