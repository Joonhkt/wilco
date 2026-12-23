using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Mails and notifications in each recipient's language: mail written in the person's language,
///     send split by language, shared channels in the default language, caller's culture unchanged.
/// </summary>
[TestFixture]
public sealed class NotificationLanguageTests
{
    private readonly List<OutgoingMail> _Mails = [];
    private readonly List<TeamsMessage> _Teams = [];
    private IIntegrationStore _Store = null!;
    private ILanguageService _Languages = null!;
    private NotificationService _Service = null!;
    private LanguageScope _Caller = null!;

    [SetUp]
    public void SetUp()
    {
        _Caller = new LanguageScope(Languages.French);
        _Mails.Clear();
        _Teams.Clear();
        _Store = Substitute.For<IIntegrationStore>();
        _Store.GetManyAsync(Arg.Any<IReadOnlyCollection<IntegrationType>>(), Arg.Any<CancellationToken>()).Returns(Ready("it@example.com", "julie@example.com"));
        _Languages = Substitute.For<ILanguageService>();
        _Languages.DefaultLanguage.Returns(Languages.French);
        Speaks(("julie@example.com", Languages.English));

        var mail = Substitute.For<IMailSender>();
        mail.SendAsync(Arg.Any<IntegrationSettings>(), Arg.Do<OutgoingMail>(m => _Mails.Add(m)), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var teams = Substitute.For<ITeamsNotifier>();
        teams.SendAsync(Arg.Any<string>(), Arg.Do<TeamsMessage>(m => _Teams.Add(m)), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var journal = Substitute.For<INotificationLog>();
        journal.AddAsync(Arg.Any<NotificationDto>()).Returns(1L);
        var dispatcher = new NotificationDispatcher(mail, teams, Substitute.For<IOdooTicketService>(), Substitute.For<IWebhookSender>(), journal,
            PublicAddressFixture.FromEnvironment("https://wilco.example.com"), Substitute.For<ISettingsService>(), TimeProvider.System, NullLogger<NotificationDispatcher>.Instance);
        _Service = new NotificationService(_Store, new NoWebhooks(), dispatcher, _Languages, NullLogger<NotificationService>.Instance);
    }

    [TearDown]
    public void TearDown() => _Caller.Dispose();

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("NotifyItAsync_WhenItRecipientsSpeakTwoLanguages_ShouldMailEachInItsLanguageAndTeamsInTheDefaultOne", NotifyItAsync_WhenItRecipientsSpeakTwoLanguages_ShouldMailEachInItsLanguageAndTeamsInTheDefaultOne),
            ("SendToUserAsync_WhenTheRecipientChoseEnglish_ShouldWriteTheMailInEnglishAndKeepTheCallerCulture", SendToUserAsync_WhenTheRecipientChoseEnglish_ShouldWriteTheMailInEnglishAndKeepTheCallerCulture),
            ("SendToUserAsync_WhenLanguagesCannotBeRead_ShouldStillSendInTheDefaultLanguage", SendToUserAsync_WhenLanguagesCannotBeRead_ShouldStillSendInTheDefaultLanguage),
            ("SendReportAsync_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguage", SendReportAsync_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguage),
            ("SendToUserAsync_WhenTheRecipientHasNoAccount_ShouldUseTheDefaultLanguage", SendToUserAsync_WhenTheRecipientHasNoAccount_ShouldUseTheDefaultLanguage),
            ("SendEventAsync_WhenTheEventHasItsOwnLinkLabel_ShouldWriteItInTheRecipientLanguage", SendEventAsync_WhenTheEventHasItsOwnLinkLabel_ShouldWriteItInTheRecipientLanguage));

        async Task NotifyItAsync_WhenItRecipientsSpeakTwoLanguages_ShouldMailEachInItsLanguageAndTeamsInTheDefaultOne()
        {
            _Languages.DefaultLanguage.Returns(Languages.English);
            Speaks(("it@example.com", Languages.French), ("julie@example.com", Languages.English));

            var report = await _Service.NotifyItAsync(Culture, null, createTicket: false, null, AppUser.System);

            Assert.Multiple(() =>
            {
                Assert.That(report.Results.Select(r => r.Channel), Is.EquivalentTo(new[] { NotificationChannel.Email, NotificationChannel.Email, NotificationChannel.Teams }));
                Assert.That(_Mails.Select(m => (m.Subject, m.To.Single())),
                    Is.EquivalentTo(new[] { ("fr-FR 1,5", "it@example.com"), ("en-GB 1.5", "julie@example.com") }));
                Assert.That(_Teams.Single().Title, Is.EqualTo("en-GB 1.5"));
            });
        }

        async Task SendToUserAsync_WhenTheRecipientChoseEnglish_ShouldWriteTheMailInEnglishAndKeepTheCallerCulture()
        {
            var result = await _Service.SendToUserAsync("Julie@example.com", Culture, null, AppUser.System);

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(NotificationStatus.Sent));
                Assert.That(_Mails.Single().Subject, Is.EqualTo("en-GB 1.5"));
                Assert.That(CultureInfo.CurrentUICulture.Name, Is.EqualTo("fr-FR"), "culture de l'appelant rétablie");
                Assert.That(CultureInfo.CurrentCulture.Name, Is.EqualTo("fr-FR"));
            });
        }

        async Task SendToUserAsync_WhenLanguagesCannotBeRead_ShouldStillSendInTheDefaultLanguage()
        {
            _Languages.ForRecipientsAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<IReadOnlyDictionary<string, string>>(new InvalidOperationException("base en panne")));

            var result = await _Service.SendToUserAsync("julie@example.com", Culture, null, AppUser.System);

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(NotificationStatus.Sent));
                Assert.That(_Mails.Single().Subject, Is.EqualTo("fr-FR 1,5"));
            });
        }

        async Task SendReportAsync_WhenRecipientsSpeakTwoLanguages_ShouldSendOneMailPerLanguage()
        {
            var result = await _Service.SendReportAsync(["it@example.com", "julie@example.com", "paul@example.com"],
                () => new ReportMailContent(Culture().Subject, "<p>html</p>", "texte"), null, AppUser.System);

            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(NotificationStatus.Sent));
                Assert.That(_Mails.Select(m => (m.Subject, string.Join(",", m.To))),
                    Is.EquivalentTo(new[] { ("fr-FR 1,5", "it@example.com,paul@example.com"), ("en-GB 1.5", "julie@example.com") }));
            });
        }

        async Task SendToUserAsync_WhenTheRecipientHasNoAccount_ShouldUseTheDefaultLanguage()
        {
            _Languages.DefaultLanguage.Returns(Languages.English);
            Speaks(("bob@client.example", Languages.English));

            await _Service.SendToUserAsync("bob@client.example", Culture, null, AppUser.System);

            Assert.That(_Mails.Single().Subject, Is.EqualTo("en-GB 1.5"));
        }

        async Task SendEventAsync_WhenTheEventHasItsOwnLinkLabel_ShouldWriteItInTheRecipientLanguage()
        {
            _Languages.DefaultLanguage.Returns(Languages.English);

            await _Service.SendEventAsync([IntegrationType.Teams], () => Culture() with { LinkLabel = "Voir · " + CultureInfo.CurrentUICulture.Name },
                new NotificationLink(null, null, "/audit", "Libellé figé"), AppUser.System);

            Assert.That(_Teams.Single().Actions.Single(), Is.EqualTo(new TeamsAction("Voir · en-GB", "https://wilco.example.com/audit")));
        }
    }

    /// <summary>Message that says in which culture it was written (text and number).</summary>
    private static NotificationText Culture() =>
        new($"{CultureInfo.CurrentUICulture.Name} {1.5.ToString(CultureInfo.CurrentCulture)}", "corps");

    /// <summary>Language retained for each requested address (the others: default language, like the real service).</summary>
    private void Speaks(params (string Email, string Language)[] choices) =>
        _Languages.ForRecipientsAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var chosen = choices.ToDictionary(c => c.Email, c => c.Language, StringComparer.Ordinal);
            IReadOnlyDictionary<string, string> found = call.Arg<IEnumerable<string>>().Select(e => e.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal)
                .ToDictionary(e => e, e => chosen.GetValueOrDefault(e) ?? _Languages.DefaultLanguage, StringComparer.Ordinal);
            return Task.FromResult(found);
        });

    /// <summary>No outgoing webhook (the repository is internal to the API: no substitute possible).</summary>
    private sealed class NoWebhooks : IWebhookStore
    {
        public Task<IReadOnlyList<WebhookDto>> GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<WebhookDto>>([]);
        public Task<IReadOnlyList<WebhookTarget>> GetTargetsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<WebhookTarget>>([]);
        public Task<WebhookDto?> SaveAsync(string? id, WebhookRequest request, string by, CancellationToken ct) => Task.FromResult<WebhookDto?>(null);
        public Task<WebhookDto?> DeleteAsync(string id, CancellationToken ct) => Task.FromResult<WebhookDto?>(null);
        public Task RecordTestAsync(string id, bool success, string message, CancellationToken ct) => Task.CompletedTask;
    }

    private static IReadOnlyDictionary<IntegrationType, IntegrationSettings> Ready(params string[] itRecipients) => new Dictionary<IntegrationType, IntegrationSettings>
    {
        [IntegrationType.Smtp] = new()
        {
            Type = IntegrationType.Smtp, Enabled = true, Url = "smtp.example.com",
            Options = new IntegrationOptions { FromAddress = "wilco@example.com", ItRecipients = itRecipients }
        },
        [IntegrationType.Teams] = new() { Type = IntegrationType.Teams, Enabled = true, Secret = "https://teams.example/webhook" },
        [IntegrationType.Odoo] = IntegrationSettings.Default(IntegrationType.Odoo)
    };
}
