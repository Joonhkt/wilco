using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Header bell on the fake Proxmox: a stopped node rings in "Nodes", is marked read, disappears on its
///     return and rings again at the next failure; a family turned off in My account no longer rings; "Mark all read" empties the badge.
/// </summary>
[TestFixture]
public sealed class BellIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public Task SetUp() => _Factory.ResetAsync();

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Bell_WhenANodeStopsComesBackAndStopsAgain_ShouldRingReadForgetAndRingAgain()
    {
        var (dc, node) = await DatacenterAsync();
        var key = $"nodes:node:{dc.Id}:{node}";

        var before = await GetAsync<BellDto>("/api/bell");
        await StopAsync(node);
        var down = await GetAsync<BellDto>("/api/bell");
        await SendAsync<bool>(HttpMethod.Post, "/api/bell/read", new BellReadRequest { Keys = [key, "inconnue:x"] });
        var read = await GetAsync<BellDto>("/api/bell");
        _Factory.FakePveState.PowerOn(node);
        await CheckAsync();
        var back = await GetAsync<BellDto>("/api/bell");
        await StopAsync(node);
        var again = await GetAsync<BellDto>("/api/bell");

        Assert.Multiple(() =>
        {
            Assert.That(before.Items.Select(i => i.Key), Does.Not.Contain(key));
            var line = down.Items.Single(i => i.Key == key);
            Assert.That(line.Title, Is.EqualTo($"{node} injoignable"));
            Assert.That(line.Detail, Is.EqualTo(dc.Name));
            Assert.That(line.ReadAt, Is.Null);
            Assert.That(down.New, Is.EqualTo(before.New + 1));
            Assert.That(down.Families.Single(f => f.Family == BellFamily.Nodes) is { Allowed: true, Followed: true, New: >= 1 }, Is.True);
            Assert.That(read.Items.Single(i => i.Key == key).ReadAt, Is.Not.Null, "lue sur tous ses appareils");
            Assert.That(read.New, Is.EqualTo(before.New));
            Assert.That(back.Items.Select(i => i.Key), Does.Not.Contain(key), "nœud revenu : la ligne s'efface");
            Assert.That(again.Items.Single(i => i.Key == key).ReadAt, Is.Null, "nouvelle panne : elle sonne de nouveau");
        });
    }

    [Test]
    public async Task Bell_WhenNodesAreMutedInMyAccount_ShouldStopRingingAndKeepTheFamilyListed()
    {
        var (dc, node) = await DatacenterAsync();
        await StopAsync(node);

        var families = await SendAsync<IReadOnlyList<BellFamilyDto>>(HttpMethod.Put, "/api/bell/families", new BellFamiliesRequest { Muted = [BellFamily.Nodes] });
        var muted = await GetAsync<BellDto>("/api/bell");
        var listed = await GetAsync<IReadOnlyList<BellFamilyDto>>("/api/bell/families");
        await SendAsync<IReadOnlyList<BellFamilyDto>>(HttpMethod.Put, "/api/bell/families", new BellFamiliesRequest());
        var followed = await GetAsync<BellDto>("/api/bell");

        Assert.Multiple(() =>
        {
            Assert.That(families.Single(f => f.Family == BellFamily.Nodes).Followed, Is.False);
            Assert.That(listed.Select(f => f.Family), Is.EqualTo(BellRules.Families));
            Assert.That(muted.Items.Any(i => i.Family == BellFamily.Nodes), Is.False, "famille coupée : plus de ligne ni de pastille");
            Assert.That(followed.Items.Any(i => i.Key == $"nodes:node:{dc.Id}:{node}"), Is.True, "rallumée : elle sonne de nouveau");
        });
    }

    [Test]
    public async Task ReadAll_WhenAFamilyIsChosen_ShouldMarkThatFamilyOnly()
    {
        var (dc, node) = await DatacenterAsync();
        await StopAsync(node);

        var other = await SendAsync<BellDto>(HttpMethod.Post, "/api/bell/read-all", new BellReadAllRequest { Family = BellFamily.Admin });
        var all = await SendAsync<BellDto>(HttpMethod.Post, "/api/bell/read-all", new BellReadAllRequest { Family = BellFamily.Nodes });

        Assert.Multiple(() =>
        {
            Assert.That(other.Items.Single(i => i.Key == $"nodes:node:{dc.Id}:{node}").ReadAt, Is.Null);
            Assert.That(all.Items.Where(i => i.Family == BellFamily.Nodes).All(i => i.ReadAt is not null), Is.True);
            Assert.That(all.Families.Single(f => f.Family == BellFamily.Nodes).New, Is.Zero);
        });
    }

    [Test]
    public async Task Posts_WhenANotificationIsSentForADatacenter_ShouldReachOnlyPeopleWhoSeeIt()
    {
        var (dc, _) = await DatacenterAsync();
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        await posts.PostEventAsync(BackupFailed(dc.Name));
        // 500 more recent rows of another datacenter do not hide theirs.
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            var mine = await db.BellPosts.AsNoTracking().OrderByDescending(p => p.Id).FirstAsync(p => p.Kind == NotificationCatalog.BackupFailed);
            db.BellPosts.AddRange(Enumerable.Range(1, 500).Select(i => new BellPostRow
            {
                Key = $"autre-{i}", Family = mine.Family, Kind = mine.Kind, Scope = mine.Scope, ScopeId = mine.ScopeId.Replace(dc.Id, "autre-dc", StringComparison.Ordinal),
                Texts = mine.Texts, Link = mine.Link, Tone = mine.Tone, At = mine.At.AddSeconds(i)
            }));
            await db.SaveChangesAsync();
        }

        var seen = await posts.ForAsync(Viewer(dc.Id), new HashSet<BellFamily> { BellFamily.Backups }, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None);
        var other = await posts.ForAsync(Viewer("autre-dc"), new HashSet<BellFamily> { BellFamily.Backups }, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(seen.Single().Title, Is.EqualTo("Passage en échec : job-1"));
            Assert.That(seen.Single().Detail, Is.EqualTo(dc.Name));
            Assert.That(other, Has.Count.EqualTo(1), "personne qui ne voit que l'autre datacenter : ses 500 lignes, une seule fois (même titre)");
        });
    }

    [Test]
    public async Task Posts_WhenALaboEnvironmentExpires_ShouldAlsoRingTheOwnerWhoIsNoApproverAndHasNoVerifiedMail()
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.LaboEnvironments.Add(new LaboEnvironmentRow
            {
                Id = "env-expire", Name = "env-expire", OwnerId = "user:lim", OwnerName = "Lim", OwnerEmail = "Lim@Example.org", DatacenterId = "dc", ModelName = "m",
                State = LaboState.Ready, CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
            });
            await db.SaveChangesAsync();
        }

        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        await posts.PostEventAsync(new NotificationOccurrence(NotificationCatalog.LaboExpiring, "", "env-expire", null, new LocalText(() => "Labo : env-expire expire dans 1 j"),
            "/lab/environments/env-expire", 1));
        var labo = new HashSet<BellFamily> { BellFamily.Labo };
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        // Without a verified address (Email null), the person is recognized by their identifier.
        BellViewer Person(string id) => new("user:" + id, null, labo, false, new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:" + id, Grants = [] }, new AppUser("user:" + id, id + "@example.org", [], null, null));

        var owner = await posts.ForAsync(Person("lim"), labo, since, CancellationToken.None);
        var stranger = await posts.ForAsync(Person("autre"), labo, since, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(owner.Single().Title, Is.EqualTo("Labo : env-expire expire dans 1 j"), "le propriétaire sans droit d'approbation est prévenu");
            Assert.That(stranger, Is.Empty, "un autre sans droit : rien");
        });
    }

    [Test]
    public async Task ForAsync_WhenAccountIsEnglish_ShouldReturnEnglishKeptText()
    {
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        await posts.PostEventAsync(new NotificationOccurrence(NotificationCatalog.BackupFailed, "", "t-lang", null,
            new LocalText(() => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "Backup failed: web1" : "Sauvegarde en échec : web1"), "/backups"));
        var backups = new HashSet<BellFamily> { BellFamily.Backups };
        var viewer = new BellViewer("user:t23", null, backups, false, new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:t23", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)] },
            new AppUser("user:t23", "t23@example.org", [], null, null));

        // Titles read in the request language (the title of a row is rendered in the language of whoever reads it, when it is read).
        IReadOnlyList<string> english;
        using (new CultureScope("en-GB"))
            english = [.. (await posts.ForAsync(viewer, backups, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None)).Select(i => i.Title)];
        var french = await posts.ForAsync(viewer, backups, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(english, Is.EqualTo(new[] { "Backup failed: web1" }), "un compte en anglais lit le texte anglais gardé");
            Assert.That(french.Select(i => i.Title), Is.EqualTo(new[] { "Sauvegarde en échec : web1" }));
        });
    }

    /// <summary>The answer to an extension request or the expiry reminder rings in the bell of the person without a mail address.</summary>
    [Test]
    public async Task SendToUser_WhenThePersonHasNoMailButAnId_ShouldRingHerBellOnlyHers()
    {
        var link = new NotificationLink(AuditEntityTypes.LaboEnvironment, "env-t7", "/lab/environments/env-t7");
        await _Factory.Services.GetRequiredService<INotificationService>().SendToUserAsync(null, () => new NotificationText("Prolongation accordée", "ok"), link, AppUser.System,
            personId: "user:t7");
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        var labo = new HashSet<BellFamily> { BellFamily.Labo };
        BellViewer Person(string id) => new("user:" + id, null, labo, false, new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:" + id, Grants = [] }, new AppUser("user:" + id, id + "@example.org", [], null, null));

        var owner = await posts.ForAsync(Person("t7"), labo, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None);
        var other = await posts.ForAsync(Person("autre"), labo, DateTimeOffset.UtcNow.AddDays(-1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(owner.Select(i => i.Title), Is.EqualTo(new[] { "Prolongation accordée" }));
            Assert.That(other, Is.Empty);
        });
    }

    [Test]
    public async Task Bell_WhenTheSameMailIsSentTwice_ShouldRingOnceInMyBell()
    {
        var notifications = _Factory.Services.GetRequiredService<INotificationService>();
        var link = new NotificationLink(AuditEntityTypes.Job, "j1", "/jobs/j1");
        await notifications.SendToUserAsync("tester@example.com", "Maintenance finie", "Tout est revenu.", link, AppUser.System);
        await notifications.SendToUserAsync("Tester@Example.com", "Maintenance finie", "Tout est revenu.", link, AppUser.System);

        var bell = await GetAsync<BellDto>("/api/bell");

        Assert.That(bell.Items.Where(i => i.Title == "Maintenance finie").Select(i => (i.Family, i.Link)),
            Is.EqualTo(new[] { (BellFamily.Tasks, "/jobs/j1") }), "un mail à ma personne : une seule ligne, dans Tâches");
    }

    [Test]
    public async Task Choices_WhenTheBellIsSwitchedOffForAFamily_ShouldHideItsNotificationsAndKeepTeamsGreyedWithoutDestination()
    {
        await _Factory.Services.GetRequiredService<INotificationService>()
            .SendToUserAsync("tester@example.com", "Maintenance finie", "Tout est revenu.", new NotificationLink(AuditEntityTypes.Job, "j2", "/jobs/j2"), AppUser.System);

        var off = await SendAsync<NotificationChoicesDto>(HttpMethod.Put, "/api/bell/choices",
            new NotificationChoicesRequest { Choices = [new NotificationChoiceDto { Family = BellFamily.Tasks, Route = NotificationRoute.Bell, Enabled = false }] });
        var bell = await GetAsync<BellDto>("/api/bell");
        var teams = (await GetAsync<NotificationChoicesDto>("/api/bell/choices")).Choices.Single(c => c is { Family: BellFamily.Tasks, Route: NotificationRoute.Teams });

        Assert.Multiple(() =>
        {
            Assert.That(off.Choices.Single(c => c is { Family: BellFamily.Tasks, Route: NotificationRoute.Bell }) is { Enabled: false, Personal: true }, Is.True);
            Assert.That(bell.Items.Any(i => i.Title == "Maintenance finie"), Is.False, "cloche coupée pour Tâches : plus de ligne");
            Assert.That(teams, Is.Not.Null.And.Property(nameof(NotificationChoiceDto.Available)).False, "Teams : grisé tant que ma destination n'est pas réglée");
        });
    }

    [Test]
    public async Task VerifiedMail_WhenALocalAccountVerifiedItsAddress_ShouldGiveTheStoredMailNotTheLogin()
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "zoe", Login = "zoe", DisplayName = "Zoé", Email = "zoe@example.com", EmailVerifiedAt = DateTimeOffset.UtcNow, Enabled = true });
            db.Users.Add(new UserRow { Id = "ian", Login = "ian", DisplayName = "Ian", Email = "ian@example.com", Enabled = true });
            await db.SaveChangesAsync();
        }

        var accounts = _Factory.Services.GetRequiredService<IAccountService>();
        var login = new AppUser("zoe", "zoe", [], null, null);
        var verified = await accounts.VerifiedMailAsync(new EffectiveAccessDto { PrincipalId = AccountRules.LocalPrefix + "zoe" }, login, default);
        var pending = await accounts.VerifiedMailAsync(new EffectiveAccessDto { PrincipalId = AccountRules.LocalPrefix + "ian" }, login, default);

        Assert.Multiple(() =>
        {
            Assert.That(verified, Is.EqualTo("zoe@example.com"));
            Assert.That(pending, Is.Null, "adresse pas encore vérifiée : aucune adresse utilisable");
        });
    }

    [Test]
    public async Task Posts_WhenAProfileDefaultsToMail_ShouldMailItsCoveredPeople()
    {
        var (dc, _) = await DatacenterAsync();
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "lea", Login = "lea", DisplayName = "Léa", Email = "lea@example.com", EmailVerifiedAt = DateTimeOffset.UtcNow, Enabled = true });
            // Address never verified (typed at account creation): My account greys out mail, nothing goes there.
            db.Users.Add(new UserRow { Id = "ian", Login = "ian", DisplayName = "Ian", Email = "ian@example.com", Enabled = true });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, "lea", Profiles.LectureInfra);
        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, "ian", Profiles.LectureInfra);
        using (var smtp = await _Client.PutAsJsonAsync($"/api/integrations/{IntegrationType.Smtp}", new IntegrationUpsertRequest
               {
                   Enabled = true, Url = "127.0.0.1", Port = 1, Options = new IntegrationOptions { FromAddress = "wilco@example.com", Security = SmtpSecurity.None }
               }, ApiFactory.Json))
            Assert.That(smtp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var defaults = await SendAsync<NotificationChoicesDto>(HttpMethod.Put, $"/api/rights/roles/{Profiles.LectureInfra}/notifications",
            new NotificationChoicesRequest { Choices = [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Mail, Enabled = true }] });

        await _Factory.Services.GetRequiredService<IBellPosts>().PostEventAsync(BackupFailed(dc.Name));
        // The same run failing again, another day of the week: a second mail.
        await _Factory.Services.GetRequiredService<IBellPosts>().PostEventAsync(BackupFailed(dc.Name));

        await using var check = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.Multiple(() =>
        {
            Assert.That(defaults.Choices.Single(c => c is { Family: BellFamily.Backups, Route: NotificationRoute.Mail }).Enabled, Is.True);
            Assert.That(check.Notifications.Count(n => n.Channel == NotificationChannel.Email && n.Recipient == "lea@example.com"), Is.EqualTo(2),
                "Léa voit le datacenter et son profil a le mail : un mail tenté à son adresse à chaque échec");
            Assert.That(check.Notifications.Count(n => n.Channel == NotificationChannel.Email && n.Recipient == "ian@example.com"), Is.Zero,
                "adresse de Ian jamais vérifiée : aucun mail");
        });
    }

    /// <summary>The same object notified again (new break-glass sign-in) updates its row and makes it ring again.</summary>
    [Test]
    public async Task Posts_WhenTheSameObjectIsNotifiedAgain_ShouldUpdateItsLineAndRingAgain()
    {
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        var admin = new HashSet<BellFamily> { BellFamily.Admin };
        var viewer = new BellViewer("user:adm", "adm@example.org", admin, false, new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:adm", Grants = [new AccessGrant(Capabilities.RightsManage, ScopeType.All, null, null)] },
            new AppUser("user:adm", "adm@example.org", [], null, null));
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await posts.PostEventAsync(Login("10.0.0.1"));
        var key = (await posts.ForAsync(viewer, admin, since, CancellationToken.None)).Single().Key;
        await using (var db = await contexts.CreateDbContextAsync())
        {
            db.BellReads.Add(new BellReadRow { OwnerId = "user:adm", Key = key, Family = BellFamily.Admin, ReadAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await posts.PostEventAsync(Login("10.0.0.2"));
        var again = await posts.ForAsync(viewer, admin, since, CancellationToken.None);
        await using var check = await contexts.CreateDbContextAsync();

        Assert.Multiple(() =>
        {
            Assert.That(again.Select(i => i.Title), Is.EqualTo(new[] { "Connexion au compte de secours : admin, depuis 10.0.0.2" }), "une ligne, la dernière connexion");
            Assert.That(check.BellReads.Any(r => r.Key == key), Is.False, "elle sonne de nouveau : plus lue");
        });

        static NotificationOccurrence Login(string ip) => new(NotificationCatalog.BreakGlassLogin, "", "bg-1", null,
            new LocalText(() => "Connexion au compte de secours : admin, depuis " + ip), "/audit");
    }

    /// <summary>A recipient of the mail service who chose mail receives it when the common mail did not go out (Teams-only rule).</summary>
    [Test]
    public async Task Raise_WhenAnItRecipientChoseMailAndTheRuleHasNoMail_ShouldStillMailHer()
    {
        var (dc, _) = await DatacenterAsync();
        await LeaWithMailAsync(itRecipient: true);
        await _Factory.Services.GetRequiredService<INotificationRulesService>().SaveAsync(new NotificationRulesUpdate
        {
            Rules = [new NotificationRuleDto { EventId = NotificationCatalog.BackupFailed, Immediate = true, Systems = [IntegrationType.Teams] }]
        }, AppUser.System, CancellationToken.None);

        await _Factory.Services.GetRequiredService<INotificationEvents>().RaiseAsync(BackupFailed(dc.Name));

        await using var check = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.That(check.Notifications.Count(n => n.Channel == NotificationChannel.Email && n.Recipient.Contains("lea@example.com")), Is.EqualTo(1),
            "aucun mail commun (Teams seulement) : Léa, destinataire de la messagerie, reçoit le mail qu'elle a choisi");
    }

    /// <summary>A role default for the bell still applies after the person changed another family.</summary>
    [Test]
    public async Task Choices_WhenARoleDefaultChangesAfterIChangedAnotherBellSwitch_ShouldFollowTheRole()
    {
        var choices = _Factory.Services.GetRequiredService<INotificationChoices>();
        var viewer = new BellViewer("user:y", "y@example.org", new HashSet<BellFamily> { BellFamily.Tasks, BellFamily.Nodes, BellFamily.Backups }, false,
            new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:y", Profiles = [Profiles.LectureInfra], Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)] },
            new AppUser("user:y", "y@example.org", [], null, null));
        NotificationChoiceDto Bell(BellFamily family, bool on) => new() { Family = family, Route = NotificationRoute.Bell, Enabled = on };
        NotificationChoiceDto Cell(NotificationChoicesDto dto, BellFamily family) => dto.Choices.Single(c => c.Family == family && c.Route == NotificationRoute.Bell);

        await choices.SetProfileAsync(Profiles.LectureInfra, [Bell(BellFamily.Backups, false)], AppUser.System, CancellationToken.None);
        await choices.SetMineAsync(viewer, [Bell(BellFamily.Nodes, false)], CancellationToken.None);
        await choices.SetProfileAsync(Profiles.LectureInfra, [Bell(BellFamily.Backups, true)], AppUser.System, CancellationToken.None);
        var on = await choices.GetMineAsync(viewer, CancellationToken.None);
        var muted = await choices.MutedAsync(viewer, CancellationToken.None);
        await choices.SetProfileAsync(Profiles.LectureInfra, [Bell(BellFamily.Backups, false)], AppUser.System, CancellationToken.None);
        var off = await choices.GetMineAsync(viewer, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Cell(on, BellFamily.Backups) is { Enabled: true, Personal: false, FromProfile: true }, Is.True, "le rôle rallume Sauvegardes : suivi, « profil »");
            Assert.That(Cell(on, BellFamily.Nodes) is { Enabled: false, Personal: true }, Is.True, "mon choix reste « à moi »");
            Assert.That(muted, Is.EquivalentTo(new[] { BellFamily.Nodes }));
            Assert.That(Cell(off, BellFamily.Backups) is { Enabled: false, FromProfile: true }, Is.True, "le rôle l'éteint : suivi");
        });
    }

    /// <summary>The old bell setting (one list for all families) reads as choices, and is undone family by family.</summary>
    [Test]
    public async Task Choices_WhenAnOldBellListExists_ShouldReadItAsMyChoicesAndDropItFamilyByFamily()
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.BellPreferences.Add(new BellPreferenceRow { OwnerId = "user:z", Muted = nameof(BellFamily.Vulnerabilities), UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var choices = _Factory.Services.GetRequiredService<INotificationChoices>();
        var viewer = new BellViewer("user:z", "z@example.org", new HashSet<BellFamily> { BellFamily.Vulnerabilities, BellFamily.Nodes }, false,
            new ConnectivityViewer(false, new HashSet<string>(), false), new EffectiveAccessDto { PrincipalId = "user:z", Grants = [] },
            new AppUser("user:z", "z@example.org", [], null, null));
        var before = (await choices.GetMineAsync(viewer, CancellationToken.None)).Choices.Single(c => c is { Family: BellFamily.Vulnerabilities, Route: NotificationRoute.Bell });
        var after = (await choices.SetMineAsync(viewer, [new NotificationChoiceDto { Family = BellFamily.Vulnerabilities, Route = NotificationRoute.Bell, Enabled = true }],
            CancellationToken.None)).Choices.Single(c => c is { Family: BellFamily.Vulnerabilities, Route: NotificationRoute.Bell });

        await using var check = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        Assert.Multiple(() =>
        {
            Assert.That(before is { Enabled: false, Personal: true }, Is.True);
            Assert.That(after is { Enabled: true, Personal: true }, Is.True);
            Assert.That(check.BellPreferences.Any(p => p.OwnerId == "user:z"), Is.False, "plus rien dans l'ancienne liste");
        });
    }

    /// <summary>A blocked local sign-in rings for the admins even without a configured mail service or Teams.</summary>
    [Test]
    public async Task LocalLogin_WhenNoSystemIsConfiguredAndTheThresholdIsReached_ShouldRingTheAdmins()
    {
        var notifier = _Factory.Services.GetRequiredService<LocalLoginNotifier>();
        for (var i = 0; i < 12; i++)
            await notifier.RecordAsync("t17-intrus", "203.0.113.7", LocalLoginOutcome.Failed);

        // Sent in the background (sign-in does not wait for the channels): the bell is written shortly after.
        var posted = 0;
        for (var wait = 0; wait < 40 && posted == 0; wait++)
        {
            await Task.Delay(250);
            await using var check = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            posted = check.BellPosts.Count(p => p.Family == BellFamily.Admin && p.Kind == NotificationCatalog.LocalLoginBlocked);
        }
        Assert.That(posted, Is.EqualTo(1));
    }

    /// <summary>Léa (infrastructure read, mail chosen by her profile for backups), mail service configured; recipient of the mail service or not.</summary>
    private async Task LeaWithMailAsync(bool itRecipient)
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "lea", Login = "lea", DisplayName = "Léa", Email = "lea@example.com", EmailVerifiedAt = DateTimeOffset.UtcNow, Enabled = true });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, "lea", Profiles.LectureInfra);
        using (var smtp = await _Client.PutAsJsonAsync($"/api/integrations/{IntegrationType.Smtp}", new IntegrationUpsertRequest
               {
                   Enabled = true, Url = "127.0.0.1", Port = 1,
                   Options = new IntegrationOptions { FromAddress = "wilco@example.com", Security = SmtpSecurity.None, ItRecipients = itRecipient ? ["lea@example.com"] : [] }
               }, ApiFactory.Json))
            Assert.That(smtp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await SendAsync<NotificationChoicesDto>(HttpMethod.Put, $"/api/rights/roles/{Profiles.LectureInfra}/notifications",
            new NotificationChoicesRequest { Choices = [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Mail, Enabled = true }] });
    }

    private static NotificationOccurrence BackupFailed(string datacenter) => new(NotificationCatalog.BackupFailed, datacenter, "job-1", null,
        new LocalText(() => "Passage en échec : job-1"), "/backups");

    private static BellViewer Viewer(string datacenterId) => new("user:x", "x@example.org", new HashSet<BellFamily> { BellFamily.Backups }, false,
        new ConnectivityViewer(false, new HashSet<string>(), false),
        new EffectiveAccessDto { PrincipalId = "user:x", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, datacenterId, null)] },
        new AppUser("user:x", "x@example.org", [], null, null));

    /// <summary>Test datacenter with three nodes, checked once; the node to stop (the first, by name).</summary>
    private async Task<(DatacenterDto Datacenter, string Node)> DatacenterAsync()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var inventory = _Factory.Services.GetRequiredService<IInventoryService>();
        var nodes = (await inventory.GetNodesAsync(await inventory.GetDatacenterAsync(dc.Id, CancellationToken.None), CancellationToken.None))
            .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        await CheckAsync();
        return (dc, nodes[0]);
    }

    private async Task StopAsync(string node)
    {
        _Factory.FakePveState.NodeCommand(node, "shutdown");
        await CheckAsync();
    }

    private Task CheckAsync() => _Factory.Services.GetRequiredService<IConnectivityService>().CheckAllAsync(CancellationToken.None);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
