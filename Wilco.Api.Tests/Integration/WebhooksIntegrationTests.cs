using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Outgoing webhooks end to end against the fake webhook of the fake services: address and secret never returned, signed test
///     recorded in the journal, retries, sending of an event chosen in "To", rights.
/// </summary>
[TestFixture]
public sealed class WebhooksIntegrationTests
{
    private const string Base = "http://fake-services.test/webhook/";
    private const string Secret = "cle-hmac-de-test";

    private WebApplication _Services = null!;
    private FakeServicesState _State = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _State = _Services.Services.GetRequiredService<FakeServicesState>();
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Notifications:PublicUrl"] = "https://wilco.test" })
        {
            FakeServices = () => _Services.GetTestServer()
        };
        _Client = _Factory.CreateClient();
        // A single retry, without a pause: the tests stay fast.
        await SetSettingAsync(NotificationsSettings.WebhookRetries.Key, "1");
        await SetSettingAsync(NotificationsSettings.WebhookPauseSeconds.Key, "0");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Save_WhenAddressAndSecretGiven_ShouldEncryptThemAndNeverSendThemBack()
    {
        var response = await _Client.PostAsJsonAsync("/api/webhooks",
            new WebhookRequest { Name = "CI GitLab", Format = WebhookFormat.Json, Url = Base + "ci?token=jeton-dans-l-adresse", Secret = Secret }, ApiFactory.Json);
        var raw = await response.Content.ReadAsStringAsync();
        var list = await _Client.GetStringAsync("/api/webhooks");
        var saved = (await GetAsync<IReadOnlyList<WebhookDto>>("/api/webhooks")).Single(w => w.Name == "CI GitLab");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(raw + list, Does.Not.Contain("jeton-dans-l-adresse").And.Not.Contain(Secret));
            Assert.That(saved is { Host: "fake-services.test", HasSecret: true, Enabled: true, SecretUnreadable: false }, Is.True);
        });
    }

    [Test]
    public async Task Save_WhenAddressMissing_ShouldAnswerValidationError()
    {
        var response = await _Client.PostAsJsonAsync("/api/webhooks", new WebhookRequest { Name = "Sans adresse" }, ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Test_WhenWebhookAnswers_ShouldSignThePayloadAndRecordItInTheJournal()
    {
        var hook = await CreateAsync("Essai signé", "essai-signe", WebhookFormat.Json, Secret);

        var result = await SendAsync<IntegrationTestResult>(HttpMethod.Post, $"/api/webhooks/{hook.Id}/test", new WebhookRequest { Name = hook.Name });
        var call = _State.WebhookCalls.Last(c => c.Path == "essai-signe");
        var journal = await GetAsync<NotificationPage>("/api/notifications?channel=Webhook");
        var after = (await GetAsync<IReadOnlyList<WebhookDto>>("/api/webhooks")).Single(w => w.Id == hook.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(call.Event, Is.EqualTo(WebhookPayload.TestEvent));
            Assert.That(call.Signature, Is.EqualTo(WebhookPayload.Signature(Secret, call.Raw)), "signée avec le secret enregistré");
            Assert.That(call.SignatureV1, Is.EqualTo(WebhookPayload.SignatureV1(Secret, call.Timestamp!, call.Raw)), "v1 : heure signée");
            Assert.That(call.ContentType, Does.StartWith("application/json"));
            Assert.That(JsonDocument.Parse(call.Raw).RootElement.GetProperty("link").GetString(), Is.EqualTo("https://wilco.test/integrations"));
            Assert.That(journal.Items.Any(n => n is { Channel: NotificationChannel.Webhook, Status: NotificationStatus.Sent, Recipient: "Essai signé · fake-services.test" }),
                Is.True, "au journal : nom et hôte, jamais l'adresse");
            Assert.That(after.LastTestSuccess, Is.True);
        });
    }

    [Test]
    public async Task Save_WhenFormatChangedOrSecretCleared_ShouldClearLastTest()
    {
        var hook = await CreateAsync("Format changé", "format-change", WebhookFormat.Json, Secret);
        await SendAsync<IntegrationTestResult>(HttpMethod.Post, $"/api/webhooks/{hook.Id}/test", new WebhookRequest { Name = hook.Name });
        var tested = (await GetAsync<IReadOnlyList<WebhookDto>>("/api/webhooks")).Single(w => w.Id == hook.Id);

        var reformatted = await SendAsync<WebhookDto>(HttpMethod.Put, $"/api/webhooks/{hook.Id}", new WebhookRequest { Name = hook.Name, Format = WebhookFormat.Slack, Enabled = true });
        await SendAsync<IntegrationTestResult>(HttpMethod.Post, $"/api/webhooks/{hook.Id}/test", new WebhookRequest { Name = hook.Name, Format = WebhookFormat.Slack });
        var retested = (await GetAsync<IReadOnlyList<WebhookDto>>("/api/webhooks")).Single(w => w.Id == hook.Id);
        var unsecured = await SendAsync<WebhookDto>(HttpMethod.Put, $"/api/webhooks/{hook.Id}",
            new WebhookRequest { Name = hook.Name, Format = WebhookFormat.Slack, Enabled = true, ClearSecret = true });

        Assert.Multiple(() =>
        {
            Assert.That(tested.LastTestAt, Is.Not.Null, "essai noté");
            Assert.That(reformatted.LastTestAt, Is.Null, "autre format : le dernier essai ne dit plus rien");
            Assert.That(retested.LastTestAt, Is.Not.Null, "nouvel essai noté");
            Assert.That(unsecured.HasSecret, Is.False);
            Assert.That(unsecured.LastTestAt, Is.Null, "secret effacé : le dernier essai ne dit plus rien");
        });
    }

    [Test]
    public async Task SaveAndTest_WhenTheAddressChangesWithoutTheSecret_ShouldAskForItAgain()
    {
        var hook = await CreateAsync("Adresse changée", "adresse-1", WebhookFormat.Json, Secret);
        var moved = new WebhookRequest { Name = hook.Name, Format = WebhookFormat.Json, Enabled = true, Url = Base + "adresse-2" };

        var test = await _Client.PostAsJsonAsync($"/api/webhooks/{hook.Id}/test", moved, ApiFactory.Json);
        var save = await _Client.PutAsJsonAsync($"/api/webhooks/{hook.Id}", moved, ApiFactory.Json);
        var received = _State.WebhookCalls.Any(c => c.Path == "adresse-2");
        var same = await _Client.PutAsJsonAsync($"/api/webhooks/{hook.Id}", moved with { Url = Base + "adresse-1" }, ApiFactory.Json);
        var typed = await _Client.PutAsJsonAsync($"/api/webhooks/{hook.Id}", moved with { Secret = "autre-cle-hmac" }, ApiFactory.Json);
        var cleared = await _Client.PutAsJsonAsync($"/api/webhooks/{hook.Id}", moved with { Url = Base + "adresse-3", ClearSecret = true }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That((test.StatusCode, save.StatusCode), Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)));
            Assert.That(received, Is.False, "secret enregistré jamais utilisé vers la nouvelle adresse");
            Assert.That(new[] { same, typed, cleared }.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Test_WhenServerFailsOrRefuses_ShouldTryOnceThenRecordIt()
    {
        var failing = await CreateAsync("En panne", "fail-essai", WebhookFormat.Slack, null);
        var refusing = await CreateAsync("Refus", "refuse-essai", WebhookFormat.Mattermost, null);

        var failed = await SendAsync<IntegrationTestResult>(HttpMethod.Post, $"/api/webhooks/{failing.Id}/test", new WebhookRequest { Name = failing.Name, Format = failing.Format });
        var refused = await SendAsync<IntegrationTestResult>(HttpMethod.Post, $"/api/webhooks/{refusing.Id}/test",
            new WebhookRequest { Name = refusing.Name, Format = refusing.Format });
        var journal = await GetAsync<NotificationPage>("/api/notifications?channel=Webhook&status=Failed");

        Assert.Multiple(() =>
        {
            Assert.That(failed.Success, Is.False);
            Assert.That(failed.Message, Does.Contain("HTTP 500").And.Not.Contain("essais"));
            Assert.That(_State.WebhookCalls.Count(c => c.Path == "fail-essai"), Is.EqualTo(1), "un essai manuel n'est jamais retenté (les envois réels le sont)");
            Assert.That(_State.WebhookCalls.Where(c => c.Path == "fail-essai").Select(c => c.Signature), Is.All.Null, "sans secret, pas de signature");
            Assert.That(refused.Success, Is.False);
            Assert.That(_State.WebhookCalls.Count(c => c.Path == "refuse-essai"), Is.EqualTo(1), "un refus n'est pas retenté");
            Assert.That(journal.Items.Count(n => n.Recipient.StartsWith("En panne", StringComparison.Ordinal) || n.Recipient.StartsWith("Refus", StringComparison.Ordinal)),
                Is.EqualTo(2), "échecs notés au journal des notifications");
        });
    }

    [Test]
    public async Task Test_WhenNotSavedYet_ShouldSendWithTheFormValues()
    {
        var result = await SendAsync<IntegrationTestResult>(HttpMethod.Post, "/api/webhooks/test",
            new WebhookRequest { Name = "Pas encore enregistré", Format = WebhookFormat.Slack, Url = Base + "formulaire" });
        var call = _State.WebhookCalls.Last(c => c.Path == "formulaire");

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(JsonDocument.Parse(call.Raw).RootElement.GetProperty("text").GetString(), Does.StartWith("*Essai du webhook « Pas encore enregistré »*"));
        });
    }

    [Test]
    public async Task Event_WhenRuleSendsToTheWebhook_ShouldPostTheMailTextWithTheObjectLink()
    {
        var hook = await CreateAsync("Slack infra", "slack-evenement", WebhookFormat.Slack, Secret);
        var rule = (await GetAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.BackupFailed)
            with { Immediate = true, Systems = [], Webhooks = [hook.Id] };
        var rules = await SendAsync<NotificationRulesDto>(HttpMethod.Put, "/api/notification-rules", new NotificationRulesUpdate { Rules = [rule] });

        await _Factory.Services.GetRequiredService<INotificationEvents>().RaiseAsync(new NotificationOccurrence(NotificationCatalog.BackupFailed, "Metz", "passage-1",
            null, "Sauvegarde en échec : cob-db1", "/backups/passage-1"));
        var call = _State.WebhookCalls.Last(c => c.Path == "slack-evenement");
        var text = JsonDocument.Parse(call.Raw).RootElement.GetProperty("text").GetString();

        Assert.Multiple(() =>
        {
            Assert.That(rules.Webhooks.Single(w => w.Id == hook.Id) is { Name: "Slack infra", Ready: true }, Is.True, "une pastille dans « Vers »");
            Assert.That(rules.Rules.Single(r => r.EventId == NotificationCatalog.BackupFailed).Webhooks, Is.EqualTo(new[] { hook.Id }));
            Assert.That(call.Event, Is.EqualTo(NotificationCatalog.BackupFailed));
            Assert.That(call.Signature, Is.EqualTo(WebhookPayload.Signature(Secret, call.Raw)));
            Assert.That(text, Does.StartWith("*Sauvegarde en échec : cob-db1*\n"), "même titre que le mail");
            Assert.That(text, Does.Contain("Metz").And.Contain("<https://wilco.test/backups/passage-1|"), "lien vers la page de l'objet");
        });
    }

    [Test]
    public async Task Delete_WhenWebhookRemoved_ShouldLeaveTheEventRules()
    {
        var hook = await CreateAsync("Éphémère", "ephemere", WebhookFormat.Json, null);
        var rule = (await GetAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.Maintenance)
            with { Immediate = true, Webhooks = [hook.Id] };
        await SendAsync<NotificationRulesDto>(HttpMethod.Put, "/api/notification-rules", new NotificationRulesUpdate { Rules = [rule] });

        var deleted = await _Client.DeleteAsync($"/api/webhooks/{hook.Id}");
        var rules = await GetAsync<NotificationRulesDto>("/api/notification-rules");
        var again = await _Client.DeleteAsync($"/api/webhooks/{hook.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(rules.Webhooks.Select(w => w.Id), Does.Not.Contain(hook.Id));
            Assert.That(rules.Rules.Single(r => r.EventId == NotificationCatalog.Maintenance).Webhooks, Is.Empty);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Webhooks_WhenCallerIsNotAdmin_ShouldBeForbidden()
    {
        await using var factory = new ApiFactory(roles: "Support");
        using var client = factory.CreateClient();

        var list = await client.GetAsync("/api/webhooks");
        var add = await client.PostAsJsonAsync("/api/webhooks", new WebhookRequest { Name = "x", Url = Base + "x" }, ApiFactory.Json);
        var test = await client.PostAsJsonAsync("/api/webhooks/test", new WebhookRequest { Name = "x", Url = Base + "x" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(test.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task CreateToken_WhenAWebhookOfTheRuleIsDown_ShouldAnswerAtOnceAndStillJournalTheAttempts()
    {
        var hook = await CreateAsync("Jeton en panne", "fail-jeton", WebhookFormat.Json, null);
        var rule = (await GetAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.ApiToken)
            with { Immediate = true, Systems = [], Webhooks = [hook.Id] };
        await SendAsync<NotificationRulesDto>(HttpMethod.Put, "/api/notification-rules", new NotificationRulesUpdate { Rules = [rule] });
        await SetSettingAsync(NotificationsSettings.WebhookPauseSeconds.Key, "3");
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            using var response = await _Client.PostAsJsonAsync("/api/me/tokens",
                new ApiTokenCreateRequest { Name = "envoi-sans-attente", Days = 7, Scope = ApiTokenScopes.ReadAll }, ApiFactory.Json);
            var elapsed = stopwatch.Elapsed;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            NotificationPage journal;
            do
            {
                await Task.Delay(250);
                journal = await GetAsync<NotificationPage>("/api/notifications?channel=Webhook&status=Failed");
            }
            while (!journal.Items.Any(n => n.Recipient.StartsWith("Jeton en panne", StringComparison.Ordinal)) && DateTime.UtcNow < deadline);

            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "la création n'attend pas les essais du webhook");
                Assert.That(journal.Items.Any(n => n.Recipient.StartsWith("Jeton en panne", StringComparison.Ordinal)), Is.True, "les essais restent au journal");
            });
        }
        finally
        {
            await SetSettingAsync(NotificationsSettings.WebhookPauseSeconds.Key, "0");
        }
    }

    [Test]
    public async Task LocalSignIn_WhenTheThresholdIsReachedAndAWebhookIsDown_ShouldNotWaitForTheWebhook()
    {
        var hook = await CreateAsync("Connexion en panne", "fail-connexion", WebhookFormat.Json, null);
        var rule = (await GetAsync<NotificationRulesDto>("/api/notification-rules")).Rules.Single(r => r.EventId == NotificationCatalog.LocalLoginBlocked)
            with { Immediate = true, Systems = [], Webhooks = [hook.Id] };
        await SendAsync<NotificationRulesDto>(HttpMethod.Put, "/api/notification-rules", new NotificationRulesUpdate { Rules = [rule] });
        await SetSettingAsync(NotificationsSettings.WebhookPauseSeconds.Key, "3");
        try
        {
            var notifier = _Factory.Services.GetRequiredService<LocalLoginNotifier>();
            var slowest = TimeSpan.Zero;
            for (var i = 0; i < 12; i++)
            {
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                await notifier.RecordAsync("connexion-sans-attente", "203.0.113.9", LocalLoginOutcome.Failed);
                slowest = TimeSpan.FromTicks(Math.Max(slowest.Ticks, stopwatch.Elapsed.Ticks));
            }
            var deadline = DateTime.UtcNow.AddSeconds(30);
            NotificationPage journal;
            do
            {
                await Task.Delay(250);
                journal = await GetAsync<NotificationPage>("/api/notifications?channel=Webhook&status=Failed");
            }
            while (!journal.Items.Any(n => n.Recipient.StartsWith("Connexion en panne", StringComparison.Ordinal)) && DateTime.UtcNow < deadline);

            Assert.Multiple(() =>
            {
                Assert.That(slowest, Is.LessThan(TimeSpan.FromSeconds(1)), "la connexion n'attend pas les essais du webhook");
                Assert.That(journal.Items.Any(n => n.Recipient.StartsWith("Connexion en panne", StringComparison.Ordinal)), Is.True, "les essais restent au journal");
            });
        }
        finally
        {
            await SetSettingAsync(NotificationsSettings.WebhookPauseSeconds.Key, "0");
        }
    }

    [Test]
    public async Task Save_WhenSixCreationsWithTheSameNameRunTogether_ShouldCreateOneAndRefuseFive()
    {
        var statuses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var response = await _Client.PostAsJsonAsync("/api/webhooks", new WebhookRequest { Name = "Doublon simultané", Format = WebhookFormat.Json, Url = Base + "doublon" }, ApiFactory.Json);
            return response.StatusCode;
        }));
        var created = (await GetAsync<IReadOnlyList<WebhookDto>>("/api/webhooks")).Count(w => w.Name == "Doublon simultané");

        Assert.Multiple(() =>
        {
            Assert.That(statuses.Count(s => s == HttpStatusCode.OK), Is.EqualTo(1));
            Assert.That(statuses.Count(s => s == HttpStatusCode.Conflict), Is.EqualTo(5));
            Assert.That(created, Is.EqualTo(1));
        });
    }

    private Task<WebhookDto> CreateAsync(string name, string path, WebhookFormat format, string? secret) =>
        SendAsync<WebhookDto>(HttpMethod.Post, "/api/webhooks", new WebhookRequest { Name = name, Format = format, Url = Base + path, Secret = secret });

    private async Task SetSettingAsync(string key, string value)
    {
        using var response = await _Client.PutAsJsonAsync("/api/settings/" + key, new SettingUpdateRequest { Value = value }, ApiFactory.Json);
        Assert.That(response.IsSuccessStatusCode, Is.True, key);
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        using var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
