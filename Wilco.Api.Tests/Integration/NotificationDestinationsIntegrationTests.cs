using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Every notification through every channel: my Teams (fake Graph) and my webhook (fake webhook) receive the families that my choices or my
///     profile allow, never those I turned off; the address of my webhook never comes out.
/// </summary>
[TestFixture]
public sealed class NotificationDestinationsIntegrationTests
{
    private const string Token = "jeton-dans-l-adresse-perso";
    private const string Owner = AccountRules.LocalPrefix + "lea";

    private WebApplication _Services = null!;
    private FakeServicesState _State = null!;
    private FakeTeams _Teams = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _State = _Services.Services.GetRequiredService<FakeServicesState>();
        _Teams = new FakeTeams();
        _Factory = new ApiFactory(extraServices: services => services.AddSingleton<IPersonalTeams>(_Teams).AddSingleton<IHostAddressResolver, FakeResolver>()) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [SetUp]
    public Task SetUp()
    {
        _Teams.Sent.Clear();
        return _Factory.ResetAsync();
    }

    [Test]
    public async Task Posts_WhenAPersonSetTeamsAndWebhook_ShouldSendOnlyWhatHerChoicesAndProfileAllow()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "lea", Login = "lea", DisplayName = "Léa", Email = "lea@example.com", Enabled = true });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, "lea", Profiles.LectureInfra);
        var lea = Lea();
        var destinations = _Factory.Services.GetRequiredService<INotificationDestinations>();
        await destinations.SaveWebhookAsync(lea, new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://fake-services.test/webhook/perso?t=" + Token }, default);
        await destinations.LinkTeamsAsync(lea, default);
        var choices = _Factory.Services.GetRequiredService<INotificationChoices>();
        await choices.SetProfileAsync(Profiles.LectureInfra,
            [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Webhook, Enabled = true }], AppUser.System, default);
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();

        await posts.PostEventAsync(BackupFailed(dc.Name, "job-1"));
        var byProfile = (Hooks(), TeamsSent());

        await choices.SetMineAsync(lea, [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Teams, Enabled = true }], default);
        await posts.PostEventAsync(BackupFailed(dc.Name, "job-2"));
        var chosen = (Hooks(), TeamsSent());

        // Teams box sent twice (true then false): the last one wins, without a key error.
        await choices.SetMineAsync(lea, [
            new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Teams, Enabled = true },
            new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Teams, Enabled = false },
            new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Webhook, Enabled = false }], default);
        await posts.PostEventAsync(BackupFailed(dc.Name, "job-3"));

        Assert.Multiple(() =>
        {
            Assert.That(byProfile, Is.EqualTo((1, 0)), "aucun choix de Léa : le défaut du profil (webhook) vaut, pas Teams");
            Assert.That(chosen, Is.EqualTo((2, 1)), "Léa coche Teams : il part aussi, le webhook du profil continue");
            Assert.That((Hooks(), TeamsSent()), Is.EqualTo((2, 1)), "Léa coupe les deux : rien ne part, son choix passe avant le profil");
        });
    }

    [Test]
    public async Task Destinations_WhenTheWebhookIsSaved_ShouldNeverSendItsAddressBackAndTestShouldReachIt()
    {
        var saved = await _Client.PutAsJsonAsync("/api/bell/destinations/webhook",
            new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://fake-services.test/webhook/perso-essai?t=" + Token }, ApiFactory.Json);
        var raw = await saved.Content.ReadAsStringAsync();
        var read = await _Client.GetStringAsync("/api/bell/destinations");
        using var test = await _Client.PostAsync("/api/bell/destinations/webhook/test", null);
        var result = await test.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(raw + read + result, Does.Not.Contain(Token), "l'adresse (et son jeton) ne sort jamais");
            Assert.That(read, Does.Contain("fake-services.test"), "seul l'hôte s'affiche");
            Assert.That(_State.WebhookCalls.Count(c => c.Path == "perso-essai"), Is.EqualTo(1), "Tester envoie un essai à l'adresse enregistrée");
        });
    }

    [Test]
    public async Task SaveWebhook_WhenTheAddressIsAnInternalIpOrNotHttps_ShouldBeRefusedWithOneHttpsText()
    {
        using var saved = await _Client.PutAsJsonAsync("/api/bell/destinations/webhook",
            new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://10.0.0.5/hook" }, ApiFactory.Json);
        // http:// and ftp: say the same text, never "or http:// internally".
        var texts = new List<string?>();
        foreach (var url in new[] { "http://hooks.example.com/x", "ftp://hooks.example.com/x" })
        {
            using var refused = await _Client.PutAsJsonAsync("/api/bell/destinations/webhook", new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = url }, ApiFactory.Json);
            texts.Add((await refused.Content.ReadFromJsonAsync<ApiResponse<NotificationDestinationsDto>>(ApiFactory.Json))?.Error?.Message);
        }

        Assert.Multiple(() =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(texts, Is.All.EqualTo(Messages.Validation_Webhook_PersonalHttps));
        });
    }

    [Test]
    public async Task TestWebhook_WhenTheNameResolvesToAnInternalAddress_ShouldNotPost()
    {
        using var saved = await _Client.PutAsJsonAsync("/api/bell/destinations/webhook",
            new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://rebond.test/webhook/perso-rebond" }, ApiFactory.Json);
        using var test = await _Client.PostAsync("/api/bell/destinations/webhook/test", null);
        var result = await test.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(saved.IsSuccessStatusCode, Is.True, "un nom DNS passe à la saisie");
            Assert.That(_State.WebhookCalls.Count(c => c.Path == "perso-rebond"), Is.Zero, "rien ne part vers une adresse interne");
            Assert.That(result, Does.Contain("\"success\":false"));
        });
    }

    [Test]
    public async Task TestWebhook_WhenTheDnsNeverAnswers_ShouldRefuseAtTheDnsDelayWithoutPosting()
    {
        using var saved = await _Client.PutAsJsonAsync("/api/bell/destinations/webhook",
            new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://muet.test/webhook/perso-muet" }, ApiFactory.Json);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var test = await _Client.PostAsync("/api/bell/destinations/webhook/test", null);
        var result = await test.Content.ReadAsStringAsync();
        clock.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)), "refusé au délai de résolution (3 s), pas au délai du système (15 s)");
            Assert.That(_State.WebhookCalls.Count(c => c.Path == "perso-muet"), Is.Zero);
            Assert.That(result, Does.Contain("\"success\":false").And.Contain(Messages.Validation_Webhook_PersonalUnresolved.Split(':')[0].Trim()), "nom introuvable, pas « adresse interne »");
        });
    }

    /// <summary>My webhook writes to me in my language, like my mails.</summary>
    [Test]
    public async Task Posts_WhenThePersonChoseEnglish_ShouldWriteHerWebhookInEnglish()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await LeaWithWebhookAsync(Profiles.LectureInfra);
        await _Factory.Services.GetRequiredService<INotificationChoices>().SetMineAsync(Lea(),
            [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Webhook, Enabled = true }], default);
        await _Factory.Services.GetRequiredService<IUserLanguageStore>().SetAsync(Owner, "lea@example.com", Languages.English, default);

        await _Factory.Services.GetRequiredService<IBellPosts>().PostEventAsync(new NotificationOccurrence(NotificationCatalog.BackupFailed, dc.Name, "job-en", null,
            new LocalText(() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "Backup failed: job-en" : "Passage en échec : job-en"), "/backups"));

        Assert.That(_State.WebhookCalls.Last(c => c.Path == "perso").Raw, Does.Contain("Backup failed: job-en").And.Not.Contain("Passage en échec"));
    }

    /// <summary>A deleted account no longer has a webhook (address erased from the vault), choices, or bell reads.</summary>
    [Test]
    public async Task DeleteUser_WhenThePersonHadAWebhookAndChoices_ShouldForgetThem()
    {
        await LeaWithWebhookAsync(Profiles.LectureInfra);
        await _Factory.Services.GetRequiredService<INotificationChoices>().SetMineAsync(Lea(),
            [new NotificationChoiceDto { Family = BellFamily.Backups, Route = NotificationRoute.Webhook, Enabled = true }], default);
        var contexts = _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        string webhookId;
        await using (var db = await contexts.CreateDbContextAsync())
        {
            webhookId = db.NotificationDestinations.Single(d => d.OwnerId == Owner).Id;
            db.BellReads.Add(new BellReadRow { OwnerId = Owner, Key = "admin:post:x", Family = BellFamily.Admin, ReadAt = DateTimeOffset.UtcNow });
            db.BellPreferences.Add(new BellPreferenceRow { OwnerId = Owner, Muted = nameof(BellFamily.Nodes), UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        using var deleted = await _Client.DeleteAsync("/api/rights/users/lea");

        await using var check = await contexts.CreateDbContextAsync();
        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(check.NotificationDestinations.Any(d => d.OwnerId == Owner), Is.False);
            Assert.That(_Factory.Services.GetRequiredService<SecretsIntegrations>().Lire(SecretsIntegrations.PersonalWebhookUrl, webhookId, null), Is.Null,
                "adresse du webhook effacée du coffre");
            Assert.That(check.NotificationChoices.Any(c => !c.IsProfile && c.OwnerId == Owner), Is.False);
            Assert.That(check.BellReads.Any(r => r.OwnerId == Owner) || check.BellPreferences.Any(p => p.OwnerId == Owner), Is.False);
        });
    }

    // Expired permission request: written only to the requester of a real request (its own integration test), not to whoever sees the object.
    private static IEnumerable<string> BellKinds() => NotificationCatalog.Events.Select(e => e.Id)
        .Where(id => NotificationRouting.FamilyOfEvent(id) is not null && id != NotificationCatalog.RightsRequestExpired);

    /// <summary>
    ///     Each kind of notification meant for the bell, without mail or Teams configured, is
    ///     planned by the engine, arrives in the bell of whoever sees the object (never of anyone else) and goes to the webhook of whoever chose it.
    ///     The kinds shown by their own source (unreachable node, client alert, new admin, access request, fix released) have no second line.
    /// </summary>
    [TestCaseSource(nameof(BellKinds))]
    public async Task Raise_WhenNoMailNorTeamsIsConfigured_ShouldReachTheBellAndTheChosenWebhookOfWhoSeesIt(string kind)
    {
        var family = NotificationRouting.FamilyOfEvent(kind)!.Value;
        await LeaWithWebhookAsync(Profiles.AdminInfra);
        var all = BellRules.Families.ToHashSet();
        await _Factory.Services.GetRequiredService<INotificationChoices>().SetMineAsync(Lea(all),
            [.. all.Select(f => new NotificationChoiceDto { Family = f, Route = NotificationRoute.Webhook, Enabled = true })], default);
        var rules = _Factory.Services.GetRequiredService<INotificationRulesService>();
        var rule = new NotificationRuleDto { EventId = kind, Immediate = true, Systems = [IntegrationType.Smtp] };
        await rules.SaveAsync(new NotificationRulesUpdate { Rules = [rule] }, AppUser.System, default);
        var occurrence = new NotificationOccurrence(kind, "", "t17-" + kind, null, new LocalText(() => "Essai " + kind), "/");
        var now = DateTimeOffset.UtcNow;
        var hooks = Hooks();

        var step = NotificationEngineRules.Step([new NotificationState(occurrence.Key, kind, now.AddDays(-30), now.AddDays(-30), null)], [occurrence], [rule],
            rules.Defaults, [], new HashSet<string>(), now, bell: true);
        await _Factory.Services.GetRequiredService<INotificationEvents>().RaiseAsync(occurrence);

        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        var since = now.AddDays(-1);
        var seen = await posts.ForAsync(Viewer("user:voit", [Capabilities.Infrastructure, Capabilities.ClientsView, Capabilities.RightsManage, Capabilities.LaboExtensions]),
            new HashSet<BellFamily> { family }, since, default);
        var stranger = await posts.ForAsync(Viewer("user:autre", []), new HashSet<BellFamily> { family }, since, default);
        Assert.Multiple(() =>
        {
            Assert.That(step.Sends.Select(s => s.Occurrence.Key), Is.EqualTo(new[] { occurrence.Key }), "le moteur la prévoit sans système réglé");
            Assert.That(seen.Count, Is.EqualTo(NotificationRouting.ShownElsewhere(kind) ? 0 : 1), "une ligne pour qui voit l'objet (sauf source propre)");
            Assert.That(stranger, Is.Empty, "rien pour qui ne la voit pas");
            Assert.That(Hooks(), Is.EqualTo(hooks + 1), "partie au webhook choisi");
        });
    }

    private async Task LeaWithWebhookAsync(string profile)
    {
        await using (var db = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            db.Users.Add(new UserRow { Id = "lea", Login = "lea", DisplayName = "Léa", Email = "lea@example.com", Enabled = true });
            await db.SaveChangesAsync();
        }

        await RightsSeed.GrantAsync(_Factory.Services, PrincipalType.User, "lea", profile);
        await _Factory.Services.GetRequiredService<INotificationDestinations>().SaveWebhookAsync(Lea(),
            new PersonalWebhookRequest { Format = WebhookFormat.Json, Url = "https://fake-services.test/webhook/perso?t=" + Token }, default);
    }

    private static BellViewer Viewer(string id, IEnumerable<string> capabilities) => new(id, null, BellRules.Families.ToHashSet(), false,
        new ConnectivityViewer(false, new HashSet<string>(), false),
        new EffectiveAccessDto { PrincipalId = id, Grants = [.. capabilities.Select(c => new AccessGrant(c, ScopeType.All, null, null))] },
        new AppUser(id, id, [], null, null));

    private int Hooks() => _State.WebhookCalls.Count(c => c.Path == "perso");

    private int TeamsSent() => _Teams.Sent.Count;

    private static NotificationOccurrence BackupFailed(string datacenter, string job) => new(NotificationCatalog.BackupFailed, datacenter, job, null,
        new LocalText(() => "Passage en échec : " + job), "/backups");

    private static BellViewer Lea(IReadOnlySet<BellFamily>? families = null) => new(Owner, "lea@example.com", families ?? new HashSet<BellFamily> { BellFamily.Backups }, false,
        new ConnectivityViewer(false, new HashSet<string>(), false), null, new AppUser(Owner, "lea@example.com", [], null, null));

    /// <summary>Fake DNS: the fake service is public, "rebond.test" points to the internal network.</summary>
    private sealed class FakeResolver : IHostAddressResolver
    {
        public async Task<IReadOnlyList<string>> ResolveAsync(string host, CancellationToken ct)
        {
            // Silent DNS that ignores cancellation, like the system resolver.
            if (host == "muet.test")
                await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return [host == "rebond.test" ? "10.0.0.5" : "203.0.113.10"];
        }
    }

    /// <summary>Fake Graph: Entra ID connected, every person found, each message kept.</summary>
    private sealed class FakeTeams : IPersonalTeams
    {
        public List<string> Sent { get; } = [];

        public Task<bool> ReadyAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<PersonalTeamsUser?> FindAsync(string email, CancellationToken ct) => Task.FromResult<PersonalTeamsUser?>(new PersonalTeamsUser("obj-lea", "Léa"));

        public Task SendAsync(string objectId, string title, string text, string? link, CancellationToken ct)
        {
            Sent.Add(objectId + "|" + title);
            return Task.CompletedTask;
        }
    }
}
