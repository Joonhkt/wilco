using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Entities.Constants;
using Wilco.Api.Services;
using Wilco.Contrats;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Integration;

/// <summary>Passkey scopes of scheduled jobs kept in the database: one per reference, executions counted, removal by reference or person.</summary>
[TestFixture]
[Category("Integration")]
public sealed class PasskeyJobScopeStoreIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task PasskeyJobScopeStore_WhenSavedCountedAndReplaced_ShouldKeepOneProofPerReference()
    {
        var store = _Factory.Services.GetRequiredService<IPasskeyJobScopeStore>();
        await store.SaveAsync("plan:1", Preuve("plan:1", 3), CancellationToken.None);
        await store.CountRunAsync("plan:1", CancellationToken.None);
        await store.CountRunAsync("plan:1", CancellationToken.None);
        var comptee = await store.GetAsync("plan:1", CancellationToken.None);
        await store.SaveAsync("plan:1", Preuve("plan:1", 5), CancellationToken.None);
        var remplacee = await store.GetAsync("plan:1", CancellationToken.None);
        await store.SaveAsync("jeton:7", Preuve("jeton:7", 1), CancellationToken.None);
        await store.DeleteAsync(null, "oid-alice", CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(comptee?.Runs, Is.EqualTo(2));
            Assert.That(comptee?.Preuve.Portee.Gestes, Is.EqualTo(new[] { "1113" }));
            Assert.That(remplacee?.Runs, Is.EqualTo(0), "nouvelle signature : la série repart");
            Assert.That(remplacee?.Preuve.Portee.NombreMax, Is.EqualTo(5));
            Assert.That(await store.GetAsync("jeton:7", CancellationToken.None), Is.Null, "départ de la personne : ses portées tombent");
        });
    }

    // Revocations for a remote connector kept in the database, one per scope, purged once past their end.
    [Test]
    public async Task PasskeyRemoteRevocationStore_WhenKeptTwiceAndPastEnd_ShouldKeepOnePerScopeUntilItsEnd()
    {
        var store = _Factory.Services.GetRequiredService<IPasskeyRemoteRevocationStore>();
        var maintenant = DateTimeOffset.UtcNow;
        await store.KeepAsync("prod1", [new PorteeRevoquee("a", maintenant.AddHours(1)), new PorteeRevoquee("b", maintenant.AddDays(-8))], CancellationToken.None);
        await store.KeepAsync("prod1", [new PorteeRevoquee("a", maintenant.AddHours(1))], CancellationToken.None);
        await store.KeepAsync("prod2", [new PorteeRevoquee("c", maintenant.AddHours(1))], CancellationToken.None);
        // Batch with an already stored scope and a duplicate: only the duplicates are ignored, the rest is kept.
        await store.KeepAsync("prod1", [new PorteeRevoquee("a", maintenant.AddHours(2)), new PorteeRevoquee("d", maintenant.AddHours(1)),
            new PorteeRevoquee("d", maintenant.AddHours(1))], CancellationToken.None);

        var prod1 = await store.PendingAsync("prod1", CancellationToken.None);

        Assert.That(prod1.Select(r => r.Id).Order(), Is.EqualTo(new[] { "a", "d" }));
        Assert.That(prod1.Single(r => r.Id == "a").Fin, Is.EqualTo(maintenant.AddHours(2)).Within(TimeSpan.FromSeconds(1)), "the latest end is kept");
    }

    // One unreadable proof does not keep the others from being revoked on the remote connector; a revoked signature is not kept again.
    [Test]
    public async Task RevokeAsync_WhenAProofIsUnreadable_ShouldReturnTheOthersAndNeverTakeARevokedOneBack()
    {
        var store = _Factory.Services.GetRequiredService<IPasskeyJobScopeStore>();
        var preuve = Preuve("plan:1", 3);
        await store.SaveAsync("plan:1", preuve, CancellationToken.None);
        await store.SaveAsync("plan:2", Preuve("plan:2", 3), CancellationToken.None);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.PasskeyJobScopes.Where(r => r.Reference == "plan:2").ExecuteUpdateAsync(s => s.SetProperty(r => r.ProofJson, "[1]"));

        IReadOnlyList<PreuvePortee> revoquees = [];
        Exception? echec = null;
        try
        {
            revoquees = await store.RevokeAsync("oid-alice", null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            echec = ex;
        }

        var refus = await Assert.CatchAsync(() => store.SaveAsync("plan:1", preuve, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(echec, Is.Null);
            Assert.That(revoquees.Select(r => r.Portee.Job), Is.EqualTo(new[] { "plan:1" }));
            Assert.That(refus, Is.Not.Null);
            Assert.That(await store.RevokedAsync("plan:1", CancellationToken.None), Is.True);
        });
    }

    // Disarming revokes the schedules of this datacenter (not the tokens, not another datacenter); disabled account seen as gone.
    [Test]
    public async Task RevokeAsync_WhenDisarmedOnADatacenter_ShouldRevokeItsSchedulesOnlyAndSeeDisabledAccountsGone()
    {
        var store = _Factory.Services.GetRequiredService<IPasskeyJobScopeStore>();
        await store.SaveAsync("plan:1", Preuve("plan:1", 3), CancellationToken.None);
        await store.SaveAsync("jeton:7:dc-prod", Preuve("jeton:7", 1), CancellationToken.None);
        await store.SaveAsync("plan:2", Preuve("plan:2", 3) is var p ? p with { Portee = p.Portee with { Datacenter = "dc-autre" } } : null!, CancellationToken.None);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "bob", Login = "bob", DisplayName = "Bob", Enabled = false });
            await db.SaveChangesAsync();
        }

        var revoquees = await store.RevokeAsync("oid-alice", "dc-prod", CancellationToken.None);
        var encore = await store.RevokeAsync("oid-alice", "dc-prod", CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(revoquees.Select(r => r.Portee.Job), Is.EqualTo(new[] { "plan:1" }));
            Assert.That(encore, Is.Empty, "déjà révoquée");
            Assert.That(await store.GetAsync("plan:1", CancellationToken.None), Is.Null);
            Assert.That(await store.RevokedAsync("plan:1", CancellationToken.None), Is.True);
            Assert.That(await store.GetAsync("jeton:7:dc-prod", CancellationToken.None), Is.Not.Null, "jeton d'API : pas une programmation");
            Assert.That(await store.GetAsync("plan:2", CancellationToken.None), Is.Not.Null, "autre datacenter");
            Assert.That(await store.PersonGoneAsync("user:bob", CancellationToken.None), Is.True, "désactivé");
            Assert.That(await store.PersonGoneAsync("user:inconnu", CancellationToken.None), Is.True, "supprimé");
            Assert.That(await store.PersonGoneAsync("oid-alice", CancellationToken.None), Is.False, "Entra : pas vue ici");
        });
    }

    // Removing a right given to a group drops the scopes of its members.
    [Test]
    public async Task RevokeAsync_WhenRightOfAGroupRevoked_ShouldDropTheScopesOfItsMembers()
    {
        long id;
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Groups.Add(new GroupRow { Id = "g-ops", Name = "Ops" });
            db.Users.Add(new UserRow { Id = "carole", Login = "carole", DisplayName = "Carole" });
            db.GroupMembers.Add(new GroupMemberRow { GroupId = "g-ops", UserId = "carole" });
            var row = new RoleAssignmentRow { PrincipalType = PrincipalType.Group, PrincipalId = "g-ops", Profile = "SupportClient", ScopeType = ScopeType.All };
            db.RoleAssignments.Add(row);
            await db.SaveChangesAsync();
            id = row.Id;
        }

        var portees = _Factory.Services.GetRequiredService<RegistrePortees>();
        portees.Enregistrer(new PorteePasskey("local", "dc-prod", "user:carole", ["1113"], [], 3, DateTimeOffset.UtcNow.AddMinutes(30), null));
        portees.Enregistrer(new PorteePasskey("local", "dc-prod", "oid-bob", ["1113"], [], 3, DateTimeOffset.UtcNow.AddMinutes(30), null));
        var admin = new AppUser("local:admin", "admin@example.com", [UserRoles.DevOps], null, null);

        await _Factory.Services.GetRequiredService<IRightsService>().RevokeAsync(id, admin, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(portees.Actives("user:carole", "dc-prod"), Is.Empty, "membre du groupe");
            Assert.That(portees.Actives("oid-bob", "dc-prod"), Has.Count.EqualTo(1), "hors du groupe");
        });
    }

    private static PreuvePortee Preuve(string reference, int runs) =>
        new(new PorteePasskey("local", "dc-prod", "oid-alice", ["1113"], ["qemu/104"], runs, DateTimeOffset.UtcNow.AddDays(7), reference),
            "ZA", "{\"challenge\":\"x\"}", "{\"id\":\"k\"}");
}
