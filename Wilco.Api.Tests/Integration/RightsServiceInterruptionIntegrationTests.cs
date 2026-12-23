using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Role deletion cut off at save time: nothing is removed, neither the role nor its Lab quota.</summary>
[TestFixture]
public sealed class RightsServiceInterruptionIntegrationTests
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

    [Test]
    public async Task DeleteRole_WhenInterrupted_ShouldKeepQuotas()
    {
        var id = "coupure-" + Guid.NewGuid().ToString("N")[..8];
        string connection;
        await using (var db = await _Contexts.CreateDbContextAsync())
        {
            db.Roles.Add(new RoleRow { Id = id, Name = "Rôle " + id, CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "test" });
            db.LaboQuotas.Add(new LaboQuotaRow { Profile = id, MaxEnvironments = 1, MaxMemoryMb = 4096, MaxDays = 7 });
            await db.SaveChangesAsync();
            connection = db.Database.GetConnectionString()!;
        }

        var options = new DbContextOptionsBuilder<WilcoDbContext>();
        WilcoDbContextOptions.Configure(options, connection);
        options.AddInterceptors(new FailOnRoleDelete());
        var service = ActivatorUtilities.CreateInstance<RightsService>(_Factory.Services, (IDbContextFactory<WilcoDbContext>)new FixedFactory(options.Options));

        await Assert.ThrowsAsync<DbUpdateException>(() => service.DeleteRoleAsync(id, _Admin, CancellationToken.None));

        await using var check = await _Contexts.CreateDbContextAsync();
        Assert.Multiple(() =>
        {
            Assert.That(check.Roles.Any(r => r.Id == id), Is.True);
            Assert.That(check.LaboQuotas.Any(q => q.Profile == id), Is.True, "le quota part seulement avec le rôle");
        });
    }

    private sealed class FixedFactory(DbContextOptions<WilcoDbContext> options) : IDbContextFactory<WilcoDbContext>
    {
        public WilcoDbContext CreateDbContext() => new(options);
    }

    /// <summary>Cut (database lost, shutdown) at the moment of saving the role deletion.</summary>
    private sealed class FailOnRoleDelete : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<RoleRow>().Any(e => e.State == EntityState.Deleted)
                ? throw new DbUpdateException("coupure")
                : ValueTask.FromResult(result);
    }
}
