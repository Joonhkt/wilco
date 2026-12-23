using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Team SSH keys: a key removed by another request between read and write is "not found" (404), not an internal error.</summary>
[TestFixture]
public sealed class CloudInitKeyConcurrencyIntegrationTests
{
    private static readonly AppUser _Admin = new("admin", "admin@example.com", [], null, null);

    private ApiFactory _Factory = null!;
    private IDbContextFactory<WilcoDbContext> _Contexts = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    /// <summary>Service where each write is preceded by the removal of the row by "another request".</summary>
    private async Task<(CloudInitKeyService Service, long Id)> ServiceWithKeyRemovedBeforeSaveAsync()
    {
        long id;
        await using (var db = await _Contexts.CreateDbContextAsync())
        {
            var row = new CloudInitKeyRow { Name = "jules", Line = "ssh-ed25519 AAAA jules", Fingerprint = Guid.NewGuid().ToString("N"), AddedAt = DateTimeOffset.UtcNow };
            db.CloudInitKeys.Add(row);
            await db.SaveChangesAsync();
            id = row.Id;
        }

        string connection;
        await using (var db = await _Contexts.CreateDbContextAsync())
            connection = db.Database.GetConnectionString()!;
        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, connection);
        options.AddInterceptors(new RemoveRowInterceptor(_Contexts, id));
        return (new CloudInitKeyService(new FixedFactory(options.Options), Substitute.For<IAuditService>(), TimeProvider.System), id);
    }

    [Test]
    public async Task DeleteAsync_WhenAnotherRequestRemovedTheKeyFirst_ShouldAnswerNotFoundInsteadOfAnInternalError()
    {
        var (service, id) = await ServiceWithKeyRemovedBeforeSaveAsync();

        var error = await Assert.ThrowsAsync<ApiException>(() => service.DeleteAsync(id, _Admin, CancellationToken.None));

        Assert.That(error!.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task SetDefaultAsync_WhenAnotherRequestRemovedTheKeyFirst_ShouldAnswerNotFoundInsteadOfAnInternalError()
    {
        var (service, id) = await ServiceWithKeyRemovedBeforeSaveAsync();

        var error = await Assert.ThrowsAsync<ApiException>(() => service.SetDefaultAsync(id, true, _Admin, CancellationToken.None));

        Assert.That(error!.StatusCode, Is.EqualTo(404));
    }

    private sealed class FixedFactory(DbContextOptions<WilcoDbContext> options) : IDbContextFactory<WilcoDbContext>
    {
        public WilcoDbContext CreateDbContext() => new(options);
    }

    private sealed class RemoveRowInterceptor(IDbContextFactory<WilcoDbContext> contexts, long id) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await using var other = await contexts.CreateDbContextAsync(cancellationToken);
            await other.CloudInitKeys.Where(k => k.Id == id).ExecuteDeleteAsync(cancellationToken);
            return result;
        }
    }
}
