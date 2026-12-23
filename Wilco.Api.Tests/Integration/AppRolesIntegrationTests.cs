using Entities.Constants;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;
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

    /// <summary>Person of the old Entra sign-in configured on the server ("config" source), with their application roles.</summary>
    private static ExternalIdentity Person(string oid, string name, string email, IReadOnlyList<string> appRoles) =>
        new(oid, SignInRules.ConfigurationProviderId, "Entra ID", email, name, email, []) { AppRoles = appRoles };
}
