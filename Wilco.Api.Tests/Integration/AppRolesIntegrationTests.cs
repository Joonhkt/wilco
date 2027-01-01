using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     The Entra application roles of the token are kept in the database (PostgreSQL, migration) so that the Proxmox identity
///     wish, which does not have the token, gives the person the same profile as at sign-in.
/// </summary>
[TestFixture]
public sealed class AppRolesIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        _Factory.CreateClient().Dispose();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task RecordAsync_WhenAnEntraPersonCarriesAnAppRole_ShouldKeepItForTheProxmoxWish()
    {
        const string oid = "6f1c7a52-1b7e-4f0c-9d3a-2a1f0e8b7c61";
        await _Factory.Services.GetRequiredService<ExternalPeopleService>()
            .RecordAsync(Person(oid, "Alice", "alice@example.com", [UserRoles.DevOps]), CancellationToken.None);

        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using var db = await contexts.CreateDbContextAsync();
        var row = await db.ExternalPeople.AsNoTracking().SingleAsync(p => p.Id == oid);
        var person = new ProxmoxPerson(ProxmoxPersonKind.Entra, oid, "alice@example.com", true, [], oid);
        var wish = ProxmoxWishBuilder.Build([person], ProxmoxIdentityService.AppRoleAssignments(row, entra: true), "dc1").Single();

        Assert.Multiple(() =>
        {
            Assert.That(row.AppRoles, Is.EqualTo(new[] { UserRoles.DevOps }));
            Assert.That(wish.Profile, Is.EqualTo(Profiles.AdminInfra));
        });
    }

    [Test]
    public async Task RecordAsync_WhenAnEntraPersonHasNoAppRole_ShouldGiveNoProxmoxProfile()
    {
        const string oid = "0b9d2e44-5c3a-4e71-8f26-7d4c1a9e3b05";
        await _Factory.Services.GetRequiredService<ExternalPeopleService>()
            .RecordAsync(Person(oid, "Bob", "bob@example.com", []), CancellationToken.None);

        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using var db = await contexts.CreateDbContextAsync();
        var row = await db.ExternalPeople.AsNoTracking().SingleAsync(p => p.Id == oid);

        Assert.That(ProxmoxIdentityService.AppRoleAssignments(row, entra: true), Is.Empty);
    }

    /// <summary>The secret of a sign-in in use cannot be read: its people are not known, so the pass stops and nobody loses their Proxmox account.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task SynchronizeAsync_WhenTheSecretOfTheSignInCannotBeRead_ShouldTakeNobodyForGone(bool readable)
    {
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        var id = Guid.NewGuid().ToString("N");
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.SignInProviders.Add(new SignInProviderRow
            {
                Id = id, Kind = SignInProviderKind.Entra, ButtonName = "Entra test", Tenant = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString(),
                Secret = readable ? _Factory.Services.GetRequiredService<IEncryptionService>().Encrypt("secret") : "encrypted-with-another-key",
                CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([TestData.Datacenter("dc1", DatacenterProtection.Test)]));
        var access = new RemoteOnly();
        using var service = new ProxmoxIdentityService(contexts, _Factory.Services.GetRequiredService<ISignInSecrets>(), null!, datacenters, access,
            Substitute.For<ICoffreSecrets>(), Substitute.For<IAuditService>(), _Factory.Services.GetRequiredService<ISettingsService>(), TimeProvider.System,
            NullLoggerFactory.Instance);
        try
        {
            await service.SynchronizeAsync(AppUser.System, CancellationToken.None, "dc1");
        }
        catch (InvalidOperationException) when (!readable)
        {
            // Like a refused read of Graph.
        }
        finally
        {
            await using var db = await contexts.CreateDbContextAsync();
            await db.SignInProviders.Where(p => p.Id == id).ExecuteDeleteAsync();
        }

        Assert.That(access.Asked, Is.EqualTo(readable ? 1 : 0));
    }

    /// <summary>Datacenters of a remote connector: counts the passes it is asked for.</summary>
    private sealed class RemoteOnly : IProvisioningAccessFactory
    {
        public int Asked { get; private set; }

        public IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout) => throw new InvalidOperationException();

        public bool IsRemote(DatacenterRecord datacenter) => true;

        public Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
            CancellationToken ct, string? mode = null)
        {
            Asked++;
            return Task.FromResult(BilanProvisionnement.Inactif);
        }
    }

    /// <summary>Person of the old Entra sign-in configured on the server ("config" source), with their application roles.</summary>
    private static ExternalIdentity Person(string oid, string name, string email, IReadOnlyList<string> appRoles) =>
        new(oid, SignInRules.ConfigurationProviderId, "Entra ID", email, name, email, []) { AppRoles = appRoles };
}
