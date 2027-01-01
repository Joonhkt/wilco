using Entities.Settings;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Integrations;
using Wilco.Api.Services;
using Wilco.FakePve;
using Npgsql;
using Wilco.Demo;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Integrations end to end against the fake services: fake Odoo and fake Teams webhook in memory (named HTTP clients
///     redirected), SMTP mailbox on a free loopback port.
/// </summary>
[TestFixture]
public sealed class IntegrationsIntegrationTests
{
    private const string OdooKey = "cle-odoo-de-test-4f2a";
    private const string OdooUrl = "http://fake-services.test/odoo";
    private const string TeamsUrl = "http://fake-services.test/teams/webhook?sig=signature-secrete";

    private static readonly AppUser _Scheduler = new("system:labo", "planificateur du labo", [], null, null);

    private WebApplication _Services = null!;
    private FakeServicesState _State = null!;
    private int _SmtpPort;
    private ApiFactory _Base = null!;
    private WebApplicationFactory<Program> _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            OdooDatabase = "example", OdooLogin = "wilco@test.local", OdooKey = OdooKey, SmtpPort = 0, SmtpBindAddress = "127.0.0.1"
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _State = _Services.Services.GetRequiredService<FakeServicesState>();
        _SmtpPort = _Services.Services.GetRequiredService<FakeSmtpServer>().Port;

        _Base = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Notifications:PublicUrl"] = "https://wilco.test", [NotificationsSettings.TimeoutSeconds.Key] = "10"
        });
        _Factory = _Base.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient(TeamsNotifier.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _Services.GetTestServer().CreateHandler());
            services.AddHttpClient(OdooTicketService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _Services.GetTestServer().CreateHandler());
        }));
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Base.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private INotificationService Notifications => _Factory.Services.GetRequiredService<INotificationService>();

    private IntegrationUpsertRequest SmtpSettings(int? port = null) => new()
    {
        Enabled = true, Url = "127.0.0.1", Port = port ?? _SmtpPort,
        Options = new IntegrationOptions
        {
            FromAddress = "wilco@example.com", FromName = "wilco", Security = SmtpSecurity.None, ItRecipients = ["it@example.com", "infra@example.com"]
        }
    };

    private static IntegrationUpsertRequest OdooSettings(string key = OdooKey, string? requesterField = "partner_email") => new()
    {
        Enabled = true, Url = OdooUrl, Username = "wilco@test.local", Secret = key,
        Options = new IntegrationOptions { Database = "example", Model = "helpdesk.ticket", TeamId = 2, RequesterEmailField = requesterField }
    };

    private static IntegrationUpsertRequest TeamsSettings(string url = TeamsUrl) => new() { Enabled = true, Secret = url };

    private async Task ConfigureAllAsync(IntegrationUpsertRequest? smtp = null, IntegrationUpsertRequest? teams = null, IntegrationUpsertRequest? odoo = null)
    {
        await SaveAsync(IntegrationType.Smtp, smtp ?? SmtpSettings());
        await SaveAsync(IntegrationType.Teams, teams ?? TeamsSettings());
        await SaveAsync(IntegrationType.Odoo, odoo ?? OdooSettings());
    }

    [Test]
    public async Task Startup_WhenNothingConfigured_ShouldListThreeInactiveChannelsAndRecordDisabledNotifications()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var integrations = await GetAsync<IReadOnlyList<IntegrationDto>>(client, "/api/integrations");
        var report = await factory.Services.GetRequiredService<INotificationService>()
            .NotifyItAsync("Prolongation épuisée", "Julie a besoin de son environnement.", new NotificationPerson("Julie Martin", "julie@example.com"), true, null, _Scheduler);
        var journal = await GetAsync<NotificationPage>(client, "/api/notifications");
        var summary = await GetAsync<NotificationSummaryDto>(client, "/api/notifications/summary");

        Assert.Multiple(() =>
        {
            Assert.That(summary.Days, Is.EqualTo(30), "période par défaut du résumé");
            Assert.That((summary.Sent, summary.Failed, summary.Disabled), Is.EqualTo((0, 0, 3)));
            Assert.That(summary.Channels.Select(c => c.Disabled), Is.EqualTo(new[] { 1, 1, 1, 0 }), "une tentative « canal inactif » par canal, aucun webhook");
            Assert.That(integrations.Select(i => i.Type), Is.EqualTo(new[]
            {
                IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo, IntegrationType.Semaphore, IntegrationType.Guacamole, IntegrationType.UptimeKuma,
                IntegrationType.Gatus, IntegrationType.Terrakube
            }));
            Assert.That(integrations.All(i => i is { Configured: false, HasSecret: false, UpdatedAt: null }), Is.True);
            Assert.That(integrations.Single(i => i.Type == IntegrationType.Odoo).Options.Model, Is.EqualTo("helpdesk.ticket"), "valeurs par défaut proposées");
            Assert.That(report.Results.Select(r => r.Channel), Is.EquivalentTo(new[] { NotificationChannel.Odoo, NotificationChannel.Email, NotificationChannel.Teams }));
            Assert.That(report.Results.All(r => r.Status == NotificationStatus.Disabled), Is.True);
            Assert.That(report.Delivered, Is.False);
            Assert.That(journal.Items, Has.Count.EqualTo(3));
            Assert.That(journal.Items.All(n => n.Status == NotificationStatus.Disabled && n.AuthorId == "system:labo" && n.Error is not null), Is.True);
        });
    }

    [Test]
    public async Task Save_WhenSecretsGiven_ShouldKeepThemInTheVaultAndNeverSendThemBack()
    {
        var saveResponse = await _Client.PutAsJsonAsync("/api/integrations/Odoo", OdooSettings(), ApiFactory.Json);
        var saveRaw = await saveResponse.Content.ReadAsStringAsync();
        await SaveAsync(IntegrationType.Teams, TeamsSettings());
        var listRaw = await _Client.GetStringAsync("/api/integrations");
        var auditRaw = await _Client.GetStringAsync("/api/audit?module=" + Uri.EscapeDataString("Intégrations"));
        var odoo = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Odoo);
        var teams = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Teams);
        var stored = await StoredSecretAsync(IntegrationType.Odoo);

        Assert.Multiple(() =>
        {
            Assert.That(saveResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(saveRaw + listRaw + auditRaw, Does.Not.Contain(OdooKey));
            Assert.That(saveRaw + listRaw + auditRaw, Does.Not.Contain("signature-secrete"), "l'URL du webhook est un secret");
            Assert.That(odoo is { HasSecret: true, Configured: true, UpdatedBy: "tester@example.com" }, Is.True);
            Assert.That(teams is { HasSecret: true, Configured: true, Url: "fake-services.test" }, Is.True, "seul l'hôte du webhook est affiché");
            Assert.That(auditRaw, Does.Contain("IntegrationSettings"));
            Assert.That(stored, Is.Empty, "au coffre du connecteur, colonne vide");
            Assert.That(_Factory.Services.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>()
                .Lire(Wilco.Api.Data.SecretsIntegrations.Cle(Wilco.Api.Data.SecretsIntegrations.Integrations, nameof(IntegrationType.Odoo))), Is.EqualTo(OdooKey));
        });
    }

    [Test]
    public async Task Save_WhenSecretLeftEmpty_ShouldKeepTheStoredOne()
    {
        await SaveAsync(IntegrationType.Odoo, OdooSettings());

        var saved = await SaveAsync(IntegrationType.Odoo, OdooSettings() with { Secret = null, Options = OdooSettings().Options with { TeamId = 1 } });
        var test = await TestAsync(IntegrationType.Odoo, new IntegrationTestRequest { Settings = OdooSettings() with { Secret = "" } });

        Assert.Multiple(() =>
        {
            Assert.That(saved is { HasSecret: true, Options.TeamId: 1 }, Is.True);
            Assert.That(test.Success, Is.True, test.Message + " " + test.TechnicalDetails);
        });
    }

    [Test]
    public async Task SaveAndTest_WhenAddressChangesWithTheSecretLeftEmpty_ShouldRefuseAndNeverSendTheStoredSecretElsewhere()
    {
        await SaveAsync(IntegrationType.Odoo, OdooSettings());
        var elsewhere = OdooSettings() with { Secret = "", Url = "http://ailleurs.test/odoo" };

        var test = await _Client.PostAsJsonAsync("/api/integrations/Odoo/test", new IntegrationTestRequest { Settings = elsewhere }, ApiFactory.Json);
        var save = await _Client.PutAsJsonAsync("/api/integrations/Odoo", elsewhere, ApiFactory.Json);
        var otherAccount = await _Client.PostAsJsonAsync("/api/integrations/Odoo/test",
            new IntegrationTestRequest { Settings = OdooSettings() with { Secret = "", Username = "autre@test.local" } }, ApiFactory.Json);
        var retyped = await TestAsync(IntegrationType.Odoo, new IntegrationTestRequest { Settings = OdooSettings() with { Url = OdooUrl + "/" } });

        Assert.Multiple(() =>
        {
            Assert.That(test.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "le secret enregistré ne part pas vers une autre adresse");
            Assert.That(save.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(otherAccount.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "ni vers un autre compte");
            Assert.That(retyped.Success, Is.True, "secret retapé : la même adresse (« / » final ignoré) reste permise");
        });
    }

    [Test]
    public async Task Save_WhenInvalid_ShouldAnswerValidationError()
    {
        var withoutHost = await _Client.PutAsJsonAsync("/api/integrations/Smtp", SmtpSettings() with { Url = "" }, ApiFactory.Json);
        var semaphore = await _Client.PutAsJsonAsync("/api/integrations/Semaphore", new IntegrationUpsertRequest { Enabled = true, Url = "https://semaphore.test" },
            ApiFactory.Json);
        var body = await withoutHost.Content.ReadFromJsonAsync<ApiResponse<IntegrationDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(withoutHost.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(semaphore.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task NotifyIt_WhenAllChannelsConfigured_ShouldCreateTicketThenMailAndPostTeams()
    {
        await ConfigureAllAsync();
        var tickets = _State.Tickets.Count;

        var report = await Notifications.NotifyItAsync("Prolongations épuisées : vm-build", "Julie a épuisé ses prolongations.\n\nMerci de voir avec elle.",
            new NotificationPerson("Julie Martin", "julie@example.com"), true, new NotificationLink("LaboEnvironment", "env-42", "/lab/environments/env-42"),
            _Scheduler);

        var ticket = _State.Tickets[^1];
        var mail = _State.Mails[^1];
        var teams = _State.TeamsMessages[^1];
        var journal = await GetAsync<NotificationPage>(_Client, "/api/notifications?search=" + Uri.EscapeDataString("vm-build"));
        Assert.Multiple(() =>
        {
            Assert.That(report.Results.Select(r => (r.Channel, r.Status)), Is.EquivalentTo(new[]
            {
                (NotificationChannel.Odoo, NotificationStatus.Sent), (NotificationChannel.Email, NotificationStatus.Sent), (NotificationChannel.Teams, NotificationStatus.Sent)
            }), string.Join(" | ", report.Results.Select(r => r.Error)));
            Assert.That(report.Ticket?.Reference, Is.EqualTo(ticket.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(report.Ticket?.ReferenceUrl, Is.EqualTo($"{OdooUrl}/web#id={ticket.Id}&model=helpdesk.ticket&view_type=form"));
            Assert.That(_State.Tickets, Has.Count.EqualTo(tickets + 1));
            Assert.That(ticket.Name, Is.EqualTo("Prolongations épuisées : vm-build"));
            Assert.That(ticket.TeamId, Is.EqualTo(2));
            Assert.That(ticket.Text("partner_email"), Is.EqualTo("julie@example.com"));
            Assert.That(ticket.Description, Does.Contain("Julie a épuisé ses prolongations.").And.Contain("https://wilco.test/lab/environments/env-42"));
            Assert.That(mail.To, Is.EqualTo(new[] { "it@example.com", "infra@example.com" }));
            Assert.That(mail.Subject, Is.EqualTo("Prolongations épuisées : vm-build"));
            Assert.That(mail.Raw, Does.Contain("Reply-To: julie@example.com"));
            Assert.That(mail.Text, Does.Contain("Merci de voir avec elle.").And.Contain($"n° {ticket.Id}").And.Contain("https://wilco.test/lab/environments/env-42"));
            Assert.That(teams.Title, Is.EqualTo("Prolongations épuisées : vm-build"));
            Assert.That(teams.Raw, Does.Contain("Action.OpenUrl").And.Contain("Julie Martin"));
            Assert.That(journal.Items, Has.Count.EqualTo(3));
            Assert.That(journal.Items.All(n => n is { Status: NotificationStatus.Sent, EntityType: "LaboEnvironment", EntityId: "env-42" }), Is.True);
            Assert.That(journal.Items.Single(n => n.Channel == NotificationChannel.Odoo).Reference, Is.EqualTo(report.Ticket?.Reference));
        });
    }

    [Test]
    public async Task NotifyIt_WhenEveryChannelIsDown_ShouldRecordFailuresWithoutThrowing()
    {
        await ConfigureAllAsync(SmtpSettings(ClosedPort()), TeamsSettings("http://fake-services.test/teams/supprime"), OdooSettings("mauvaise-cle"));

        var report = await Notifications.NotifyItAsync("Canaux en panne", "Test de panne.", null, true, null, _Scheduler);

        Assert.Multiple(() =>
        {
            Assert.That(report.Results, Has.Count.EqualTo(3));
            Assert.That(report.Results.All(r => r.Status == NotificationStatus.Failed && !string.IsNullOrEmpty(r.Error)), Is.True);
            Assert.That(report.Results.Single(r => r.Channel == NotificationChannel.Odoo).Error, Does.Contain("refusé l'identifiant"));
            Assert.That(report.Results.Single(r => r.Channel == NotificationChannel.Email).Error, Does.Contain("injoignable"));
            Assert.That(report.Results.Single(r => r.Channel == NotificationChannel.Teams).Error, Does.Contain("HTTP 404"));
            Assert.That(report.Results.All(r => r.NotificationId is not null), Is.True, "chaque tentative est au journal");
        });
    }

    [Test]
    public async Task SendToUser_WhenTheMailIsNotAttempted_ShouldMaskTheSecretOfItsLinkInTheJournal()
    {
        const string secret = "canari-lien-42";
        await SaveAsync(IntegrationType.Smtp, SmtpSettings() with { Enabled = false });
        try
        {
            var link = new NotificationLink("Account", "7", $"/admin/decision?code={secret}");
            await Notifications.SendToUserAsync("julie@example.com", () => new NotificationText("Accès", $"Code {secret}"), link, _Scheduler, secret);
            await Notifications.SendToUserAsync("julie", () => new NotificationText("Accès", $"Code {secret}"), link, _Scheduler, secret);
        }
        finally
        {
            await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        }

        var journal = await _Client.GetStringAsync("/api/notifications");
        Assert.That(journal, Does.Contain("/admin/decision?code=").And.Not.Contain(secret));
    }

    [Test]
    public async Task SendToUser_WhenAddressInvalidOrSmtpDisabled_ShouldRecordWithoutSending()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings() with { Enabled = false });
        var mails = _State.Mails.Count;

        var disabled = await Notifications.SendToUserAsync("julie@example.com", "Rappel", "Votre environnement expire bientôt.", null, _Scheduler);
        var invalid = await Notifications.SendToUserAsync("julie", "Rappel", "Votre environnement expire bientôt.", null, _Scheduler);
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        var sent = await Notifications.SendToUserAsync("julie@example.com", "Rappel d'expiration", "Votre environnement expire bientôt.",
            new NotificationLink("LaboEnvironment", "env-7", "/lab/environments/env-7"), _Scheduler);

        Assert.Multiple(() =>
        {
            Assert.That(disabled.Status, Is.EqualTo(NotificationStatus.Disabled));
            Assert.That(invalid.Status, Is.EqualTo(NotificationStatus.Failed));
            Assert.That(sent.Status, Is.EqualTo(NotificationStatus.Sent), sent.Error);
            Assert.That(_State.Mails, Has.Count.EqualTo(mails + 1));
            Assert.That(_State.Mails[^1].To, Is.EqualTo(new[] { "julie@example.com" }));
        });
    }

    [Test]
    public async Task NotifyTeams_WhenConfigured_ShouldPostTheCard()
    {
        await SaveAsync(IntegrationType.Teams, TeamsSettings());

        var result = await Notifications.NotifyTeamsAsync("Labo : 3 environnements expirent demain", "Liste dans le labo.", new NotificationLink(null, null, "/lab/all"),
            _Scheduler);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(NotificationStatus.Sent), result.Error);
            Assert.That(_State.TeamsMessages[^1].Title, Is.EqualTo("Labo : 3 environnements expirent demain"));
            Assert.That(_State.TeamsMessages[^1].Raw, Does.Contain("https://wilco.test/lab/all"));
        });
    }

    [Test]
    public async Task Test_WhenSmtpSaved_ShouldSendTheTestMailAndRecordTheLastTest()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());

        var result = await TestAsync(IntegrationType.Smtp, new IntegrationTestRequest { Settings = SmtpSettings(), To = "admin@example.com" });
        var smtp = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Smtp);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(_State.Mails[^1].To, Is.EqualTo(new[] { "admin@example.com" }));
            Assert.That(_State.Mails[^1].Subject, Is.EqualTo("Message de test de wilco"));
            Assert.That(smtp is { LastTestSuccess: true, LastTestAt: not null }, Is.True, "le test portait sur les réglages enregistrés");
        });
    }

    [Test]
    public async Task Test_WhenPublicUrlIsEmpty_ShouldFlagTheNotificationChannelsAndTheTestMailShouldSayItHasNoLink()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        var withUrl = await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations");

        await using var withoutUrl = _Factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Notifications:PublicUrl"] = "" })));
        using var client = withoutUrl.CreateClient();
        var all = await GetAsync<IReadOnlyList<IntegrationDto>>(client, "/api/integrations");
        var response = await client.PostAsJsonAsync($"/api/integrations/{IntegrationType.Smtp}/test",
            new IntegrationTestRequest { Settings = SmtpSettings(), To = "admin@example.com" }, ApiFactory.Json);
        var result = (await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(withUrl.Any(i => i.PublicUrlMissing), Is.False, "adresse publique réglée : rien à signaler");
            Assert.That(all.Where(i => i.Type is IntegrationType.Smtp or IntegrationType.Teams or IntegrationType.Odoo).Select(i => i.PublicUrlMissing),
                Is.All.True, "messagerie, Teams et Odoo disent que leurs messages n'ont pas de lien");
            Assert.That(all.Where(i => i.Type is IntegrationType.Semaphore or IntegrationType.Guacamole).Select(i => i.PublicUrlMissing), Is.All.False);
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(result.Message, Does.Contain("Adresse publique non réglée"));
            Assert.That(_State.Mails[^1].Text, Does.Contain("Adresse de l'application"), "le mail de test le dit lui-même");
        });
    }

    [Test]
    public async Task Save_WhenOnlyTheRecipientsAndTheSenderNameChange_ShouldKeepTheLastTestButAnotherSenderClearsIt()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        await TestAsync(IntegrationType.Smtp, new IntegrationTestRequest { Settings = SmtpSettings(), To = "admin@example.com" });
        var options = SmtpSettings().Options;

        var kept = await SaveAsync(IntegrationType.Smtp, SmtpSettings() with { Options = options with { ItRecipients = ["autre@example.com"], FromName = "Autre nom" } });
        var cleared = await SaveAsync(IntegrationType.Smtp, SmtpSettings() with { Options = options with { FromAddress = "autre-expediteur@example.com" } });

        Assert.Multiple(() =>
        {
            Assert.That(kept is { LastTestSuccess: true, LastTestAt: not null }, Is.True, "seuls les destinataires et le nom changent : le test vaut toujours");
            Assert.That(cleared.LastTestAt, Is.Null, "un autre expéditeur peut être refusé par le relais : à retester");
        });
    }

    [Test]
    public async Task Save_WhenTheAssistantTestedTheseSettingsJustBefore_ShouldKeepThatTestOnTheCard()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        var draft = SmtpSettings() with { Options = SmtpSettings().Options with { FromAddress = "assistant@example.com" } };

        var result = await TestAsync(IntegrationType.Smtp, new IntegrationTestRequest { Settings = draft, To = "admin@example.com" });
        var saved = await SaveAsync(IntegrationType.Smtp, draft);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(saved is { LastTestSuccess: true, LastTestAt: not null }, Is.True, "le test de l'assistant porte sur la connexion enregistrée");
        });
    }

    [Test]
    public async Task Test_WhenFormDiffersFromSavedSettings_ShouldNotOverwriteTheLastTest()
    {
        await SaveAsync(IntegrationType.Smtp, SmtpSettings());
        await TestAsync(IntegrationType.Smtp, new IntegrationTestRequest { Settings = SmtpSettings(), To = "admin@example.com" });

        var failed = await TestAsync(IntegrationType.Smtp, new IntegrationTestRequest { Settings = SmtpSettings(ClosedPort()), To = "admin@example.com" });
        var smtp = (await GetAsync<IReadOnlyList<IntegrationDto>>(_Client, "/api/integrations")).Single(i => i.Type == IntegrationType.Smtp);

        Assert.Multiple(() =>
        {
            Assert.That(failed.Success, Is.False);
            Assert.That(failed.Message, Does.Contain("injoignable"));
            Assert.That(smtp.LastTestSuccess, Is.True, "un test de valeurs non enregistrées ne devient pas le dernier test");
        });
    }

    [Test]
    public async Task Test_WhenOdooChecked_ShouldReportVersionWithoutCreatingATicketUnlessAsked()
    {
        await SaveAsync(IntegrationType.Odoo, OdooSettings());
        var tickets = _State.Tickets.Count;

        var check = await TestAsync(IntegrationType.Odoo, new IntegrationTestRequest { Settings = OdooSettings() });
        var withTicket = await TestAsync(IntegrationType.Odoo, new IntegrationTestRequest { Settings = OdooSettings(), CreateTicket = true });
        var missingField = await TestAsync(IntegrationType.Odoo, new IntegrationTestRequest { Settings = OdooSettings(requesterField: "x_email_demandeur") });

        Assert.Multiple(() =>
        {
            Assert.That(check.Success, Is.True, check.Message + " " + check.TechnicalDetails);
            Assert.That(check.Message, Does.Contain("17.0").And.Contain("helpdesk.ticket"));
            Assert.That(withTicket.Success, Is.True, withTicket.Message);
            Assert.That(withTicket.Reference, Is.EqualTo(_State.Tickets[^1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(_State.Tickets, Has.Count.EqualTo(tickets + 1), "seul le test qui le demande crée un ticket");
            Assert.That(missingField.Success, Is.False);
            Assert.That(missingField.Message, Does.Contain("x_email_demandeur"));
        });
    }

    [Test]
    public async Task Test_WhenTeamsConfigured_ShouldPostATestCard()
    {
        var result = await TestAsync(IntegrationType.Teams, new IntegrationTestRequest { Settings = TeamsSettings() });

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(_State.TeamsMessages[^1].Title, Is.EqualTo("Message de test de wilco"));
        });
    }

    [Test]
    public async Task Notifications_WhenFiltered_ShouldPageByChannelAndStatus()
    {
        await Notifications.SendToUserAsync("adresse-invalide-1", "Filtre 1", "x", null, _Scheduler);
        await Notifications.SendToUserAsync("adresse-invalide-2", "Filtre 2", "x", null, _Scheduler);

        var first = await GetAsync<NotificationPage>(_Client, "/api/notifications?channel=Email&status=Failed&search=Filtre&pageSize=1");
        var second = await GetAsync<NotificationPage>(_Client, $"/api/notifications?channel=Email&status=Failed&search=Filtre&pageSize=1&before={first.NextCursor}");
        var teamsOnly = await GetAsync<NotificationPage>(_Client, "/api/notifications?channel=Teams&search=Filtre");

        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Single().Subject, Is.EqualTo("Filtre 2"), "le plus récent d'abord");
            Assert.That(first.HasMore, Is.True);
            Assert.That(second.Items.Single().Subject, Is.EqualTo("Filtre 1"));
            Assert.That(teamsOnly.Items, Is.Empty);
        });
    }

    [Test]
    public async Task Integrations_WhenCallerIsNotAdmin_ShouldBeForbidden()
    {
        await using var factory = new ApiFactory(roles: "Support");
        using var client = factory.CreateClient();

        var list = await client.GetAsync("/api/integrations");
        var journal = await client.GetAsync("/api/notifications");
        var summary = await client.GetAsync("/api/notifications/summary");
        var save = await client.PutAsJsonAsync("/api/integrations/Teams", TeamsSettings(), ApiFactory.Json);
        var teamsApp = await client.GetAsync("/api/integrations/entra/teams-app");

        Assert.Multiple(() =>
        {
            Assert.That(teamsApp.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(journal.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(summary.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(save.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task Startup_WhenDemoIntegrationsConfigured_ShouldRegisterThemOnce()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Integrations:Demo:SmtpHost"] = "fake-services",
            ["Integrations:Demo:SmtpPort"] = "2525",
            ["Integrations:Demo:SmtpFrom"] = "wilco@demo.local",
            ["Integrations:Demo:ItRecipients"] = "it@demo.local, infra@demo.local",
            ["Integrations:Demo:TeamsWebhook"] = "http://fake-services:8090/teams/webhook",
            ["Integrations:Demo:OdooUrl"] = "http://fake-services:8090/odoo",
            ["Integrations:Demo:OdooDatabase"] = "example",
            ["Integrations:Demo:OdooLogin"] = "wilco@demo.local",
            ["Integrations:Demo:OdooKey"] = "demo-odoo-key",
            ["Integrations:Demo:SemaphoreUrl"] = "http://fake-services:8090/semaphore",
            ["Integrations:Demo:SemaphoreToken"] = "demo-semaphore-token",
            ["Integrations:Demo:SemaphoreProjectId"] = "1",
            ["Integrations:Demo:GuacamoleUrl"] = "http://fake-services:8090/guacamole",
            ["Integrations:Demo:GuacamolePublicUrl"] = "http://localhost:8090/guacamole",
            ["Integrations:Demo:GuacamoleUser"] = "wilco",
            ["Integrations:Demo:GuacamolePassword"] = "demo-guacamole",
            ["Integrations:Demo:UptimeKumaUrl"] = "http://fake-services:8090/kuma",
            ["Integrations:Demo:GatusUrl"] = "http://fake-services:8090/gatus",
            ["Integrations:Demo:TerrakubeUrl"] = "http://fake-services:8090/terrakube",
            ["Integrations:Demo:TerrakubeToken"] = "demo-terrakube-token",
            ["Integrations:Demo:UptimeKumaSlugs"] = "clients"
        });
        using var client = factory.CreateClient();

        var integrations = await GetAsync<IReadOnlyList<IntegrationDto>>(client, "/api/integrations");
        var smtp = integrations.Single(i => i.Type == IntegrationType.Smtp);
        var semaphore = integrations.Single(i => i.Type == IntegrationType.Semaphore);
        var guacamole = integrations.Single(i => i.Type == IntegrationType.Guacamole);

        Assert.Multiple(() =>
        {
            Assert.That(integrations.All(i => i is { Configured: true, UpdatedBy: DemoSeeder.ItAdminLogin, LastTestSuccess: true }), Is.True,
                "réglés par l'équipe IT fictive, testés avec succès");
            Assert.That(smtp.Port, Is.EqualTo(2525));
            Assert.That(smtp.Options.ItRecipients, Is.EqualTo(new[] { "it@demo.local", "infra@demo.local" }));
            Assert.That(integrations.Single(i => i.Type == IntegrationType.Odoo).HasSecret, Is.True);
            Assert.That(semaphore is { HasSecret: true, Options.ProjectId: 1, Url: "http://fake-services:8090/semaphore" }, Is.True);
            Assert.That(guacamole is { HasSecret: true, Username: "wilco", Options.PublicUrl: "http://localhost:8090/guacamole" }, Is.True);
            Assert.That(integrations.Single(i => i.Type == IntegrationType.UptimeKuma).Options.StatusPages, Is.EqualTo(new[] { "clients" }));
        });
    }

    private static int ClosedPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<string?> StoredSecretAsync(IntegrationType type)
    {
        await using var connection = new NpgsqlConnection(_Base.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM integrations WHERE type = @type";
        command.Parameters.AddWithValue("type", type.ToString());
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task<IntegrationDto> SaveAsync(IntegrationType type, IntegrationUpsertRequest request)
    {
        var response = await _Client.PutAsJsonAsync($"/api/integrations/{type}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private async Task<IntegrationTestResult> TestAsync(IntegrationType type, IntegrationTestRequest request)
    {
        var response = await _Client.PostAsJsonAsync($"/api/integrations/{type}/test", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IntegrationTestResult>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
