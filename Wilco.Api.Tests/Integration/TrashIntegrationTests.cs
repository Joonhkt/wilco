using Entities.Constants;
using NUnit.Framework.Constraints;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Trash on PostgreSQL: each type goes to the trash on deletion and comes back identical; name taken again, dependency
///     gone, purge of too old items, rights per type.
/// </summary>
[TestFixture]
public sealed class TrashIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    private static readonly AppUser _Alice = new("alice", "alice@x", [UserRoles.DevOps], null, null);
    private static readonly AppUser _Pat = new("pat", "pat@x", [UserRoles.Proxmox], null, null);

    [Test]
    public async Task Wall_WhenDeletedThenRestored_ShouldComeBackAndTakeAnotherNameIfTaken()
    {
        var factory = await _Hosts.GetAsync();
        var (trash, walls) = (Trash(factory), factory.Services.GetRequiredService<IWallService>());
        await using (var db = await DbAsync(factory))
        {
            db.Walls.Add(new WallRow { Name = "noc", Title = "Salle", BlocksJson = "[]", RefreshSeconds = 30, ForceDark = true });
            await db.SaveChangesAsync();
        }

        await walls.DeleteAsync("noc", _Alice, CancellationToken.None);
        var item = (await trash.ListAsync(_Alice, CancellationToken.None)).Single();
        var back = await trash.RestoreAsync(item.Id, _Alice, CancellationToken.None);
        var wall = await walls.GetAsync("noc", CancellationToken.None);

        await walls.DeleteAsync("noc", _Alice, CancellationToken.None);
        await using (var db = await DbAsync(factory))
        {
            db.Walls.Add(new WallRow { Name = "noc", Title = "Nouveau" });
            await db.SaveChangesAsync();
        }

        var again = await trash.RestoreAsync((await trash.ListAsync(_Alice, CancellationToken.None)).Single().Id, _Alice, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(item, Has.Property(nameof(TrashItemDto.Kind)).EqualTo(TrashKinds.Wall).And.Property(nameof(TrashItemDto.DaysLeft)).EqualTo(30));
            Assert.That(back.Name, Is.EqualTo("noc"));
            Assert.That(back.Notes, Is.Empty);
            Assert.That(wall, Has.Property(nameof(WallDto.Title)).EqualTo("Salle").And.Property(nameof(WallDto.ForceDark)).True);
            Assert.That(again.Name, Is.EqualTo("noc-restaure"), "le nom a été repris entre-temps");
            Assert.That(again.Notes, Has.Count.EqualTo(1));
        });
        Assert.That(await trash.ListAsync(_Alice, CancellationToken.None), Is.Empty, "restaurer retire l'élément de la corbeille");
    }

    [Test]
    public async Task FirewallProfile_WhenDeletedThenRestored_ShouldBringBackItsApplicationsUnlessTheKeyWasReused()
    {
        var factory = await _Hosts.GetAsync();
        var trash = Trash(factory);
        var store = factory.Services.GetRequiredService<IFirewallProfileStore>();
        await using (var db = await DbAsync(factory))
        {
            db.FirewallProfileApplications.Add(new FirewallProfileApplicationRow
            {
                Id = "site-web|dc/103", TargetId = "dc/103", TargetKind = "guest", DatacenterId = "dc", VmId = 103, ProfileKey = "site-web", AppliedVersion = 1
            });
            await db.SaveChangesAsync();
        }

        var before = await store.GetAsync("site-web", CancellationToken.None);
        await store.DeleteAsync("site-web", _Alice, CancellationToken.None);
        var restored = await trash.RestoreAsync((await trash.ListAsync(_Alice, CancellationToken.None)).Single().Id, _Alice, CancellationToken.None);
        var after = await store.GetAsync("site-web", CancellationToken.None);
        var applications = await store.ApplicationsAsync("site-web", CancellationToken.None);

        // "Restore templates" seeds the deleted template again: the key is reused, the trash copy comes back alongside.
        await store.DeleteAsync("site-web", _Alice, CancellationToken.None);
        await store.RestoreBuiltinsAsync("alice@x", CancellationToken.None);
        var copy = await trash.RestoreAsync((await trash.ListAsync(_Alice, CancellationToken.None)).Single().Id, _Alice, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(restored.Name, Is.EqualTo(before!.Name));
            Assert.That(after!.Rules, Has.Count.EqualTo(before.Rules.Count));
            Assert.That(after.BuiltinKey, Is.EqualTo(before.BuiltinKey));
            Assert.That(applications, Has.Count.EqualTo(1), "l'application à la VM revient avec le profil");
            Assert.That(copy.Name, Is.EqualTo(before.Name + " (restauré)"));
            Assert.That(copy.Notes, Has.Count.EqualTo(2), "renommé, et ne retrouve plus ses VM");
        });
    }

    [Test]
    public async Task ActionSchedule_WhenRestored_ShouldComeBackDisabledOrBeRefusedIfItsDatacenterIsGone()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        var trash = Trash(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            var refused = Schedule(dc.Id, now);
            (refused.LastOutcome, refused.LastMessage) = (ActionRunOutcome.Refused, "Heure dépassée.");
            TrashBin.Add(db, TrashKinds.ActionSchedule, "Nuit", refused, _Alice, now, dc.Id);
            TrashBin.Add(db, TrashKinds.ActionSchedule, "Orpheline", Schedule("parti", now), _Alice, now.AddMinutes(-1), "parti");
            await db.SaveChangesAsync();
        }

        var items = await trash.ListAsync(_Alice, CancellationToken.None);
        var back = await trash.RestoreAsync(items.Single(i => i.Name == "Nuit").Id, _Alice, CancellationToken.None);
        await using var check = await DbAsync(factory);
        var row = await check.ActionSchedules.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(row.Active, Is.False, "revient désactivée");
            Assert.That(row.PbsArmed, Is.False);
            Assert.That(row.Arming, Is.Null, "son accord ne revient pas");
            Assert.That(row.IsStoppedByWilco(), Is.False, "coupée par la personne : l'enregistrer ne la relance pas");
            Assert.That(back.Notes, Has.Count.EqualTo(1));
        });
        await Assert.ThatAsync(() => trash.RestoreAsync(items.Single(i => i.Name == "Orpheline").Id, _Alice, CancellationToken.None), Status(409));
    }

    [Test]
    public async Task Theme_WhenDeletedThenRestored_ShouldKeepItsArchiveAndRefuseIfTheIdIsTaken()
    {
        var factory = await _Hosts.GetAsync();
        var trash = Trash(factory);
        byte[] archive = [1, 2, 3, 4];
        await using (var db = await DbAsync(factory))
        {
            db.Themes.Add(new ThemeRow { Id = "nuit-bleue", Name = "Nuit bleue", Manifest = "{}", Archive = archive, Version = "1", ImportedBy = "alice@x" });
            db.UserThemes.Add(new UserThemeRow { OwnerId = "bob", ThemeId = "nuit-bleue" });
            await db.SaveChangesAsync();
        }

        await factory.Services.GetRequiredService<IThemeService>().DeleteAsync("nuit-bleue", _Alice, CancellationToken.None);
        var item = (await trash.ListAsync(_Alice, CancellationToken.None)).Single();
        var back = await trash.RestoreAsync(item.Id, _Alice, CancellationToken.None);
        await using (var db = await DbAsync(factory))
        {
            var row = await db.Themes.SingleAsync(t => t.Id == "nuit-bleue");
            Assert.Multiple(() =>
            {
                Assert.That(row.Archive, Is.EqualTo(archive));
                Assert.That(back.Notes, Has.Count.EqualTo(1), "le choix de bob est perdu");
            });
        }

        await factory.Services.GetRequiredService<IThemeService>().DeleteAsync("nuit-bleue", _Alice, CancellationToken.None);
        await using (var db = await DbAsync(factory))
        {
            db.Themes.Add(new ThemeRow { Id = "nuit-bleue", Name = "Autre", Manifest = "{}", Archive = [9], Version = "2", ImportedBy = "alice@x" });
            await db.SaveChangesAsync();
        }

        await Assert.ThatAsync(async () => await trash.RestoreAsync((await trash.ListAsync(_Alice, CancellationToken.None)).Single().Id, _Alice, CancellationToken.None),
            Status(409));
    }

    [Test]
    public async Task Probe_WhenRestored_ShouldComeBackPausedOrBeRefusedIfItsClientIsGone()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        var trash = Trash(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            db.Clients.Add(new ClientRow { Code = "ACME", Name = "Acme", DatacenterId = dc.Id, Pool = "acme" });
            db.Probes.Add(new ProbeRow { ClientCode = "ACME", Name = "Portail", Type = "http", Target = "https://acme.example" });
            TrashBin.Add(db, TrashKinds.Probe, "Portail", new ProbeRow { ClientCode = "ACME", Name = "Portail", Type = "http", Target = "https://old.example" },
                _Alice, now, null, "ACME");
            TrashBin.Add(db, TrashKinds.Probe, "Sans client", new ProbeRow { ClientCode = "PARTI", Name = "Sans client", Type = "http", Target = "https://x" },
                _Alice, now.AddMinutes(-1), null, "PARTI");
            await db.SaveChangesAsync();
        }

        var items = await trash.ListAsync(_Alice, CancellationToken.None);
        var back = await trash.RestoreAsync(items.Single(i => i.Name == "Portail").Id, _Alice, CancellationToken.None);
        await using var check = await DbAsync(factory);
        var restored = await check.Probes.SingleAsync(p => p.Target == "https://old.example");

        Assert.Multiple(() =>
        {
            Assert.That(back.Name, Is.EqualTo("Portail (restauré)"));
            Assert.That(restored.Paused, Is.True, "revient en pause");
        });
        await Assert.ThatAsync(() => trash.RestoreAsync(items.Single(i => i.Name == "Sans client").Id, _Alice, CancellationToken.None), Status(409));
    }

    [Test]
    public async Task Rights_WhenTheRoleCannotDeleteTheKind_ShouldHideItAndRefuseToTouchIt()
    {
        var factory = await _Hosts.GetAsync();
        var trash = Trash(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            TrashBin.Add(db, TrashKinds.Wall, "noc", new WallTrashSnapshot { Wall = new WallRow { Name = "noc", Title = "noc" } }, _Alice, now);
            TrashBin.Add(db, TrashKinds.FirewallProfile, "Compta", new FirewallProfileTrashSnapshot { Profile = new FirewallProfileRow { Key = "compta", Name = "Compta" } },
                _Alice, now);
            await db.SaveChangesAsync();
        }

        var all = await trash.ListAsync(_Alice, CancellationToken.None);
        var seen = await trash.ListAsync(_Pat, CancellationToken.None);
        var wall = all.Single(i => i.Kind == TrashKinds.Wall);

        Assert.That(seen.Select(i => i.Kind), Is.EqualTo(new[] { TrashKinds.FirewallProfile }), "Proxmox gère le pare-feu, pas les murs");
        await Assert.ThatAsync(() => trash.EraseAsync(wall.Id, _Pat, CancellationToken.None), Status(403));
        await Assert.ThatAsync(() => trash.RestoreAsync(wall.Id, _Pat, CancellationToken.None), Status(403));
        Assert.That(await trash.EmptyAsync(_Pat, CancellationToken.None), Is.EqualTo(1), "vider n'efface que ce qu'on voit");
        Assert.That(await trash.ListAsync(_Alice, CancellationToken.None), Has.Count.EqualTo(1));
    }

    /// <summary>The firewall profile is deleted with "Node maintenance" on everything; the same function on a single datacenter does not show it.</summary>
    [Test]
    public async Task Rights_WhenMaintenanceIsOnlyOnOneDatacenter_ShouldHideAFirewallProfile()
    {
        var factory = await _Hosts.GetAsync();
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Capabilities.NodesMaintenance, ScopeType.All, Arg.Any<string?>(), Arg.Any<string?>()).Returns(false);
        access.Allows(Capabilities.NodesMaintenance, ScopeType.Datacenter, Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        var trash = ActivatorUtilities.CreateInstance<TrashService>(factory.Services, access);
        await using (var db = await DbAsync(factory))
        {
            TrashBin.Add(db, TrashKinds.FirewallProfile, "Compta", new FirewallProfileTrashSnapshot { Profile = new FirewallProfileRow { Key = "compta", Name = "Compta" } },
                _Alice, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        Assert.That(await trash.ListAsync(_Pat, CancellationToken.None), Is.Empty);
    }

    /// <summary>An account that does not read the whole infrastructure only sees, restores or erases the walls it created.</summary>
    [Test]
    public async Task Walls_WhenTheAccountIsLimited_ShouldSeeOnlyItsOwnWalls()
    {
        var factory = await _Hosts.GetAsync();
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);
        access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        var trash = ActivatorUtilities.CreateInstance<TrashService>(factory.Services, access);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            TrashBin.Add(db, TrashKinds.Wall, "mien", new WallTrashSnapshot { Wall = new WallRow { Name = "mien", Title = "mien", CreatedById = "alice" } }, _Alice, now);
            TrashBin.Add(db, TrashKinds.Wall, "autre", new WallTrashSnapshot { Wall = new WallRow { Name = "autre", Title = "autre", CreatedById = "bob" } }, _Alice, now);
            await db.SaveChangesAsync();
        }

        var seen = await trash.ListAsync(_Alice, CancellationToken.None);
        var all = await Trash(factory).ListAsync(_Alice, CancellationToken.None);
        var other = all.Single(i => i.Name == "autre");

        Assert.That(seen.Select(i => i.Name), Is.EqualTo(new[] { "mien" }));
        await Assert.ThatAsync(() => trash.EraseAsync(other.Id, _Alice, CancellationToken.None), Status(403));
        await Assert.ThatAsync(() => trash.RestoreAsync(other.Id, _Alice, CancellationToken.None), Status(403));
        Assert.That(await trash.EmptyAsync(_Alice, CancellationToken.None), Is.EqualTo(1), "vider n'efface que ce qu'on voit");
    }

    /// <summary>What was deleted after the list was shown is not erased with it.</summary>
    [Test]
    public async Task Empty_WhenAnItemArrivedAfterTheList_ShouldKeepIt()
    {
        var factory = await _Hosts.GetAsync();
        var trash = Trash(factory);
        async Task AddAsync(string name)
        {
            await using var db = await DbAsync(factory);
            TrashBin.Add(db, TrashKinds.Wall, name, new WallTrashSnapshot { Wall = new WallRow { Name = name, Title = name } }, _Alice, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        await AddAsync("vu");
        var shown = (await trash.ListAsync(_Alice, CancellationToken.None)).Max(i => i.Id);
        await AddAsync("arrive");
        using var client = factory.CreateClient();
        using var response = await client.DeleteAsync($"/api/trash?through={shown}");

        Assert.That(response.IsSuccessStatusCode, Is.True);
        Assert.That((await trash.ListAsync(_Alice, CancellationToken.None)).Select(i => i.Name), Is.EqualTo(new[] { "arrive" }));
    }

    [Test]
    public async Task PurgeExpired_WhenAnItemIsOlderThanTheRetention_ShouldEraseOnlyThatOne()
    {
        var factory = await _Hosts.GetAsync();
        var trash = Trash(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            TrashBin.Add(db, TrashKinds.Wall, "vieux", new WallTrashSnapshot { Wall = new WallRow { Name = "vieux", Title = "vieux" } }, _Alice, now.AddDays(-31));
            TrashBin.Add(db, TrashKinds.Wall, "recent", new WallTrashSnapshot { Wall = new WallRow { Name = "recent", Title = "recent" } }, _Alice, now.AddDays(-29));
            await db.SaveChangesAsync();
        }

        var erased = await trash.PurgeExpiredAsync(CancellationToken.None);
        var left = await trash.ListAsync(_Alice, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(erased, Is.EqualTo(1));
            Assert.That(left.Select(i => i.Name), Is.EqualTo(new[] { "recent" }));
            Assert.That(left.Single().DaysLeft, Is.EqualTo(1));
        });
    }

    /// <summary>Account limited to a few objects: it only sees, restores or erases its own walls; whoever reads the whole infrastructure sees all.</summary>
    [Test]
    public async Task Walls_WhenAccountIsLimited_ShouldOnlySeeAndTouchItsOwnWalls()
    {
        var factory = await _Hosts.GetAsync();
        var limited = Substitute.For<IAccessContext>();
        limited.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);
        limited.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        var trash = ActivatorUtilities.CreateInstance<TrashService>(factory.Services, limited);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await DbAsync(factory))
        {
            TrashBin.Add(db, TrashKinds.Wall, "des-autres", new WallTrashSnapshot { Wall = new WallRow { Name = "des-autres", Title = "A", CreatedById = _Pat.Id } }, _Pat, now);
            TrashBin.Add(db, TrashKinds.Wall, "les-miens", new WallTrashSnapshot { Wall = new WallRow { Name = "les-miens", Title = "P", CreatedById = _Alice.Id } }, _Alice, now);
            await db.SaveChangesAsync();
        }

        var mine = await trash.ListAsync(_Alice, CancellationToken.None);
        var all = await Trash(factory).ListAsync(_Alice, CancellationToken.None);
        var others = all.Single(i => i.Name == "des-autres");

        Assert.That(mine.Select(i => i.Name), Is.EqualTo(new[] { "les-miens" }));
        Assert.That(all.Select(i => i.Name), Is.EquivalentTo(new[] { "des-autres", "les-miens" }), "qui lit tout voit tout");
        await Assert.ThatAsync(() => trash.EraseAsync(others.Id, _Alice, CancellationToken.None), Status(403));
        await Assert.ThatAsync(() => trash.RestoreAsync(others.Id, _Alice, CancellationToken.None), Status(403));
        Assert.That(await trash.EmptyAsync(_Alice, CancellationToken.None), Is.EqualTo(1), "vider n'efface que ses propres murs");
        Assert.That((await Trash(factory).ListAsync(_Alice, CancellationToken.None)).Select(i => i.Name), Is.EqualTo(new[] { "des-autres" }));
    }

    [Test]
    public async Task Restore_WhenCalledInParallelOnTheSameItem_ShouldRestoreOnceAndAnswerNotFoundToTheOthers()
    {
        var factory = await _Hosts.GetAsync();
        var (trash, walls) = (Trash(factory), factory.Services.GetRequiredService<IWallService>());
        var name = "course-" + Guid.NewGuid().ToString("N")[..8];
        await using (var db = await DbAsync(factory))
        {
            db.Walls.Add(new WallRow { Name = name, Title = "Salle", BlocksJson = "[]", RefreshSeconds = 30 });
            await db.SaveChangesAsync();
        }

        await walls.DeleteAsync(name, _Alice, CancellationToken.None);
        var id = (await trash.ListAsync(_Alice, CancellationToken.None)).Single(i => i.Name == name).Id;

        // The row is held until the six callers have read it and wait for it: one that would read after the first restoration never raced it.
        await using var held = await DbAsync(factory);
        await using var hold = await held.Database.BeginTransactionAsync();
        Assert.That(await held.TrashItems.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, t => t.Name)), Is.EqualTo(1));
        var calls = Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            try
            {
                await trash.RestoreAsync(id, _Alice, CancellationToken.None);
                return (Exception?)null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }));
        // Counted outside the transaction that holds the row: PostgreSQL would show it the same sessions until its end.
        await using var watch = await DbAsync(factory);
        await ApiCalls.WaitUntilAsync(async () => await watch.Database.SqlQuery<int>(
                $"SELECT count(DISTINCT a.pid)::int AS \"Value\" FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE NOT l.granted AND a.datname = current_database()")
            .SingleAsync() >= 6, 60, "les six restaurations n'attendent pas la ligne");
        await hold.RollbackAsync();
        var results = await calls;

        await using var check = await DbAsync(factory);
        Assert.Multiple(async () =>
        {
            Assert.That(results.Count(r => r is null), Is.EqualTo(1), "une seule restauration réussit");
            Assert.That(results.Where(r => r is not null), Has.All.InstanceOf<ApiException>().And.All.Property(nameof(ApiException.StatusCode)).EqualTo(404)
                .And.All.Message.EqualTo(global::Entities.Resources.Messages.Trash_Error_AlreadyGone));
            Assert.That(await check.Walls.CountAsync(w => w.Name.StartsWith(name)), Is.EqualTo(1), "un seul mur revient");
        });
    }

    private static ITrashService Trash(ApiFactory factory)
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Arg.Any<string>(), Arg.Any<ScopeType>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(true);
        return ActivatorUtilities.CreateInstance<TrashService>(factory.Services, access);
    }

    private static Task<WilcoDbContext> DbAsync(ApiFactory factory) =>
        factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();

    private static ActionScheduleRow Schedule(string datacenterId, DateTimeOffset now) => new()
    {
        Id = 41, DatacenterId = datacenterId, Name = "Nuit", VmIdsJson = "[100]", StepsJson = "[]", WhenJson = "{}", Active = true, PbsArmed = true, Arming = "sceau",
        NextRunAt = now.AddHours(3), CreatedAt = now, UpdatedAt = now, UserId = "alice", UserEmail = "alice@x", UserRolesJson = "[\"DevOps\"]", AccessJson = "{}"
    };

    private static IResolveConstraint Status(int code) =>
        Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(code);
}
