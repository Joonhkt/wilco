using System.Diagnostics;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Mcp;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     The bell never holds the request on a slow source: client alerts (Proxmox, Semaphore, Uptime Kuma) and
///     Relocate reminders (inventory) are read in the background; the bell serves the last reading and says a source is getting ready.
/// </summary>
[TestFixture]
public sealed class BellSnapshotIntegrationTests
{
    private ApiFactory _Factory = null!;
    private IClientsService _Clients = null!;
    private IRelocationService _Relocations = null!;
    private ISettingsService _Settings = null!;
    private IJobRepository _Jobs = null!;
    private BellService _Bell = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
    }

    // One API per class: database reset and fake Proxmox rebuilt before each test, without restart.
    [SetUp]
    public async Task SetUpAsync()
    {
        await _Factory.ResetAsync();
        _Clients = Substitute.For<IClientsService>();
        _Relocations = Substitute.For<IRelocationService>();
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(NotificationsSettings.BellSnapshotSeconds).Returns(15);
        _Settings.GetInteger(NotificationsSettings.BellReadDays).Returns(7);
        _Jobs = Substitute.For<IJobRepository>();
        _Jobs.SearchAsync(Arg.Any<JobQuery>(), Arg.Any<CancellationToken>()).Returns(new JobPage());
        _Bell = new BellService(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), _Clients, _Jobs,
            Substitute.For<ITaskTracker>(), _Relocations, Substitute.For<IRightsService>(), Substitute.For<IVulnerabilityService>(),
            Substitute.For<IConnectivityService>(), Substitute.For<ISignInMethodStore>(), _Settings, TimeProvider.System, NullLogger<BellService>.Instance);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync() => await _Factory.DisposeAsync();

    private static BellViewer Viewer() => new("u1", "u1@example.org", new HashSet<BellFamily> { BellFamily.Clients }, false,
        new ConnectivityViewer(false, new HashSet<string>(), false), new EffectiveAccessDto { PrincipalId = "u1" },
        new AppUser("u1", "u1@example.org", [], null, null));

    private static ClientAlertsDto Alerts() => new()
    {
        Items =
        [
            new ClientAlertItemDto { Code = "acme", Name = "Acme", Category = ClientAlertCategory.Check, Kind = "vpn", Label = "VPN coupé", Tab = "controles" }
        ]
    };

    [Test]
    public async Task GetAsync_WhenTheClientsSourceIsSlow_ShouldAnswerAtOnceWithTheSourceMarkedPending()
    {
        var release = new TaskCompletionSource<ClientAlertsDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        _Clients.GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>()).Returns(_ => release.Task);

        var clock = Stopwatch.StartNew();
        var first = await _Bell.GetAsync(Viewer(), CancellationToken.None);
        var second = await _Bell.GetAsync(Viewer(), CancellationToken.None);
        clock.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "la source lente (jamais terminée ici) ne retient pas la cloche");
            Assert.That(first.Pending, Is.True);
            Assert.That(second.Pending, Is.True);
            Assert.That(first.Items, Is.Empty);
            Assert.That(first.Notes, Is.Empty, "en préparation n'est pas une panne");
        });
        release.SetResult(Alerts());
    }

    [Test]
    public async Task GetAsync_WhenTheClientsSourceHasAnswered_ShouldServeItsLinesWithoutReadingItAgain()
    {
        _Clients.GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>()).Returns(Alerts());

        await _Bell.GetAsync(Viewer(), CancellationToken.None);
        var ready = await WaitAsync(b => !b.Pending);
        var again = await _Bell.GetAsync(Viewer(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(ready.Items.Select(i => i.Family), Is.EqualTo(new[] { BellFamily.Clients }));
            Assert.That(again.Items, Has.Count.EqualTo(1));
            Assert.That(again.Pending, Is.False);
            _Clients.Received(1).GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>());
        });
    }

    [Test]
    public async Task GetAsync_WhenTheRemindersSourceIsSlow_ShouldNotCallTheInventoryDuringTheRequest()
    {
        var release = new TaskCompletionSource<IReadOnlyList<RelocationDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _Relocations.RemindersAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(_ => release.Task);
        var viewer = Viewer() with { Allowed = new HashSet<BellFamily> { BellFamily.Tasks }, Reminders = true };
        _Settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(7);
        _Settings.GetInteger(NotificationsSettings.BellSnapshotSeconds).Returns(15);

        var clock = Stopwatch.StartNew();
        var bell = await _Bell.GetAsync(viewer, CancellationToken.None);
        clock.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
            Assert.That(bell.Pending, Is.True);
        });
        release.SetResult([]);
    }

    [Test]
    public async Task GetAsync_WhenTheFirstReadFails_ShouldNoteTheSourceAndKeepTheOthers()
    {
        _Clients.GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>()).Returns<ClientAlertsDto>(_ => throw new InvalidOperationException("muet"));

        await _Bell.GetAsync(Viewer(), CancellationToken.None);
        var failed = await WaitAsync(b => b.Notes.Count > 0);

        Assert.Multiple(() =>
        {
            Assert.That(failed.Notes, Has.Count.EqualTo(1));
            Assert.That(failed.Pending, Is.False);
        });
    }

    [Test]
    public async Task GetAsync_WhenAnArmingCodeWasPushed_ShouldShowItToItsOwnerInSessionOnly()
    {
        // The code requested in Claude Code also goes to the person's bell; never read by a key nor under "View as".
        var notices = new BellNotices(TimeProvider.System);
        var sender = new MailMcpArmingCodeSender(Substitute.For<INotificationService>(), notices);
        var bell = new BellService(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), _Clients, _Jobs,
            Substitute.For<ITaskTracker>(), _Relocations, Substitute.For<IRightsService>(), Substitute.For<IVulnerabilityService>(),
            Substitute.For<IConnectivityService>(), Substitute.For<ISignInMethodStore>(), _Settings, TimeProvider.System, NullLogger<BellService>.Instance,
            notices: notices);
        var viewer = Viewer() with { Allowed = new HashSet<BellFamily> { BellFamily.Tasks } };

        var sent = await sender.SendAsync(viewer.User, "4821", "Migrer web1", 120, CancellationToken.None);
        var own = await bell.GetAsync(viewer, CancellationToken.None);
        var viaKey = await bell.GetAsync(viewer with { OwnSession = false }, CancellationToken.None);
        var other = await bell.GetAsync(viewer with { OwnerId = "u2", Email = "u2@example.org" }, CancellationToken.None);
        notices.RemoveCode("u1", "4821");
        var used = await bell.GetAsync(viewer, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.True, "la cloche suffit : le code part même sans messagerie");
            Assert.That(own.Items.Select(i => i.Title), Has.Some.Contains("4821"));
            Assert.That(viaKey.Items, Is.Empty, "une clé qui lit la cloche ne voit pas le code");
            Assert.That(other.Items, Is.Empty, "la cloche d'une autre personne non plus");
            Assert.That(used.Items, Is.Empty, "code servi : retiré");
        });
    }

    [Test]
    public async Task GetAsync_WhenVulnerabilitiesWereReadRecently_ShouldServeThemAndRereadInTheBackgroundWithThePersonsRights()
    {
        // Vulnerabilities kept per view; the background reread (outside a request) sees the person's scope, never "all".
        var access = new AccessContext(new Microsoft.AspNetCore.Http.HttpContextAccessor());
        var vulnerabilities = Substitute.For<IVulnerabilityService>();
        var scopes = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        vulnerabilities.GetReportAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            scopes.Enqueue(access.Scope(Capabilities.Infrastructure).IsEverything);
            return new VulnerabilityReportDto();
        });
        var bell = new BellService(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), _Clients, _Jobs,
            Substitute.For<ITaskTracker>(), _Relocations, Substitute.For<IRightsService>(), vulnerabilities,
            Substitute.For<IConnectivityService>(), Substitute.For<ISignInMethodStore>(), _Settings, TimeProvider.System, NullLogger<BellService>.Instance, access);
        var viewer = Viewer() with
        {
            Allowed = new HashSet<BellFamily> { BellFamily.Vulnerabilities },
            Access = new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc1", null)] }
        };
        _Settings.GetInteger(NotificationsSettings.BellSnapshotSeconds).Returns(1);

        await bell.GetAsync(viewer, CancellationToken.None);
        await bell.GetAsync(viewer, CancellationToken.None);
        var servedFromSnapshot = scopes.Count;
        await bell.GetAsync(viewer with { OwnerId = "u2", Email = "u2@example.org" }, CancellationToken.None);
        var otherPerson = scopes.Count;
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        var stale = await bell.GetAsync(viewer, CancellationToken.None);
        var limit = Stopwatch.StartNew();
        while (scopes.Count < 3 && limit.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(50);

        Assert.Multiple(() =>
        {
            Assert.That(servedFromSnapshot, Is.EqualTo(1), "la deuxième ouverture sert la lecture gardée");
            Assert.That(otherPerson, Is.EqualTo(2), "une autre personne a sa propre lecture");
            Assert.That(stale.Notes, Is.Empty, "plus vieille que l'intervalle : servie telle quelle");
            Assert.That(scopes.Count, Is.EqualTo(3), "puis relue en fond");
            Assert.That(scopes, Has.All.False, "toujours le périmètre de la personne, jamais tout");
        });
    }

    [Test]
    public async Task Clients_SlowSlot_IsNotSharedBetweenSessionAndLimitedKey()
    {
        // Same person, two views: their full session and a key limited to another client; the slow read of one never serves the other.
        var limited = new EffectiveAccessDto { PrincipalId = "u1", Grants = [new AccessGrant(Capabilities.ClientsView, ScopeType.Client, "autre", null)] };
        _Clients.GetAlertsAsync(Arg.Is<EffectiveAccessDto>(a => a.Grants.Count == 0), false, Arg.Any<CancellationToken>()).Returns(Alerts());
        _Clients.GetAlertsAsync(Arg.Is<EffectiveAccessDto>(a => a.Grants.Count > 0), false, Arg.Any<CancellationToken>()).Returns(new ClientAlertsDto());

        await _Bell.GetAsync(Viewer(), CancellationToken.None);
        var session = await WaitAsync(b => !b.Pending);
        var key = await _Bell.GetAsync(Viewer() with { Access = limited, OwnSession = false }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(session.Items, Has.Count.EqualTo(1), "la session complète voit l'alerte du client");
            Assert.That(key.Items, Is.Empty, "la clé limitée ne lit pas les titres de la session");
            Assert.That(key.Pending, Is.True, "sa propre lecture se prépare");
        });
    }

    [Test]
    public async Task Clients_SlowSlot_WhenReadDaysOrMutedFamiliesChange_ShouldStayWarm()
    {
        _Clients.GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>()).Returns(Alerts());

        await _Bell.GetAsync(Viewer(), CancellationToken.None);
        await WaitAsync(b => !b.Pending);
        _Settings.GetInteger(NotificationsSettings.BellReadDays).Returns(3);
        var changed = await _Bell.GetAsync(Viewer(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(changed.Pending, Is.False, "les jours des lues ne changent pas la lecture lente");
            Assert.That(changed.Items, Has.Count.EqualTo(1));
            _Clients.Received(1).GetAlertsAsync(Arg.Any<EffectiveAccessDto>(), false, Arg.Any<CancellationToken>());
        });
    }

    [Test]
    public async Task ScheduleKeys_WhenMoreThan200OtherFailures_ShouldStillFindRefusals()
    {
        var audit = _Factory.Services.GetRequiredService<IAuditService>();
        var person = new AppUser("u1", "u1@example.org", [], null, null);
        await audit.LogAsync(person, AuditActions.ActionSchedulePause, AuditEntityTypes.Setting, "s1",
            new AuditContext { EntityName = "s1", Success = false, Detail = global::Entities.Localization.AuditDetail.Of(BellRules.ScheduleKeyKey, "web1 (101)", "refus") });
        for (var i = 0; i < 250; i++)
            await audit.LogAsync(person, AuditActions.ActionSchedulePause, AuditEntityTypes.Setting, "s" + i,
                new AuditContext { EntityName = "autre", Success = false, Detail = global::Entities.Localization.AuditDetail.Of("Words_Semicolon") });

        var bell = new BellService(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), _Clients, _Jobs,
            Substitute.For<ITaskTracker>(), _Relocations, Substitute.For<IRightsService>(), Substitute.For<IVulnerabilityService>(),
            Substitute.For<IConnectivityService>(), Substitute.For<ISignInMethodStore>(), _Settings, TimeProvider.System, NullLogger<BellService>.Instance,
            audits: _Factory.Services.GetRequiredService<IDbContextFactory<AuditDbContext>>());

        var result = await bell.GetAsync(Viewer() with { Allowed = new HashSet<BellFamily> { BellFamily.Tasks } }, CancellationToken.None);

        Assert.That(result.Items.Count(i => i.Family == BellFamily.Tasks), Is.EqualTo(1), "le refus de programmation reste visible derrière 250 autres échecs");
    }

    private async Task<BellDto> WaitAsync(Func<BellDto, bool> done)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            var bell = await _Bell.GetAsync(Viewer(), CancellationToken.None);
            if (done(bell) || limit.Elapsed > TimeSpan.FromSeconds(20))
                return bell;
            await Task.Delay(50);
        }
    }
}
