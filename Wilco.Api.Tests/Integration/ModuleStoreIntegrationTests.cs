using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tests.LinkedModules;
using Wilco.Contrats.Modules;

namespace Wilco.Api.Tests.Integration;

/// <summary>The list of the modules in the database.</summary>
[TestFixture]
[Category("Integration")]
public sealed class ModuleStoreIntegrationTests
{
    private ApiFactory _Factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task SaveAsync_WhenReadBack_ShouldGiveTheSameListInPlaceOfThePreviousOne()
    {
        var store = _Factory.Services.GetRequiredService<IModuleStore>();
        var declared = ModuleHouse.Declaration("dns-1", Protection.Test);
        var linked = ModuleHouse.Linked("dns", "Our DNS") with
        {
            Origin = new Origin("dns-example", "server", "docker-1"),
            Declared = declared,
            Accepted = ModuleHouse.AllOf(declared),
            Refused = new Dictionary<string, string> { ["record.old"] = "ab" },
            Floors = new Dictionary<string, Floor> { ["record.add"] = new(Kind.Danger, true) },
            LastContact = ModuleHouse.Start,
            LastError = "bad"
        };
        var invited = ModuleHouse.Linked("new", "New") with { Invitation = new Invitation(ModuleHouse.Start, "dns", "request") };
        await store.SaveAsync([linked, invited], CancellationToken.None);

        var read = await store.AllAsync(CancellationToken.None);

        Assert.That(read.Select(m => m.Id), Is.EqualTo(new[] { "dns", "new" }));
        Assert.Multiple(() =>
        {
            Assert.That(read[0].Accepted.Change(read[0]), Is.EqualTo(linked.Accepted.Change(linked)));
            Assert.That(read[0].Declared.Functions.Select(Digests.OfFunction), Is.EqualTo(declared.Functions.Select(Digests.OfFunction)));
            Assert.That((read[0].Declared.Product, read[0].Declared.Maker, read[0].Declared.Version), Is.EqualTo((declared.Product, declared.Maker, declared.Version)));
            Assert.That(read[0].Declared.Places, Is.EqualTo(declared.Places));
            Assert.That((read[0].Origin, read[0].LastContact, read[0].LastError), Is.EqualTo((linked.Origin, linked.LastContact, linked.LastError)));
            Assert.That(read[0].Refused, Is.EqualTo(linked.Refused));
            Assert.That(read[0].Floors, Is.EqualTo(linked.Floors));
            Assert.That(read[1].Invitation, Is.EqualTo(invited.Invitation));
        });

        await store.SaveAsync([invited], CancellationToken.None);
        Assert.That((await store.AllAsync(CancellationToken.None)).Select(m => m.Id), Is.EqualTo(new[] { "new" }));
    }

    [Test]
    public async Task AllAsync_WhenARowCannotBeRead_ShouldFailInsteadOfForgettingTheModule()
    {
        var store = _Factory.Services.GetRequiredService<IModuleStore>();
        await store.SaveAsync([ModuleHouse.Linked("dns", "Our DNS")], CancellationToken.None);
        await using var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.Modules.ExecuteUpdateAsync(s => s.SetProperty(m => m.Places, """[{"id":"dns-1","label":"x","protection":"none"}]"""));

        Assert.That(await Assert.CatchAsync(() => store.AllAsync(CancellationToken.None)), Is.Not.Null);
        Assert.That(db.Database.HasPendingModelChanges(), Is.False);
    }
}
