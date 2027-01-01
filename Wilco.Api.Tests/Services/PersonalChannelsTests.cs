using Entities.Localization;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Services;

/// <summary>Sending a webhook: that of a person (My account) goes through the personal webhooks client, that of the administrator does
/// not.</summary>
[TestFixture]
public sealed class PersonalChannelsTests
{
    private IWebhookSender _Sender = null!;
    private NotificationDispatcher _Dispatcher = null!;
    private INotificationLog _Journal = null!;

    private static readonly WebhookTarget _Target = new(
        new WebhookDto { Id = "w1", Name = "perso", Format = WebhookFormat.Json, Host = "hooks.example.org", Enabled = true }, "https://hooks.example.org/x", null);

    [SetUp]
    public void SetUp()
    {
        _Sender = Substitute.For<IWebhookSender>();
        _Sender.SendAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<bool>(), Arg.Any<string?>(),
            Arg.Any<bool>()).Returns(1);
        _Journal = Substitute.For<INotificationLog>();
        _Journal.AddAsync(Arg.Any<NotificationDto>()).Returns(1L);
        _Dispatcher = new NotificationDispatcher(Substitute.For<IMailSender>(), Substitute.For<ITeamsNotifier>(), Substitute.For<IOdooTicketService>(), _Sender, _Journal,
            PublicAddressFixture.FromEnvironment("https://wilco.example.com"), Substitute.For<ISettingsService>(), TimeProvider.System,
            NullLogger<NotificationDispatcher>.Instance);
    }

    /// <summary>Whoever reads the notification log must not be able to use the personal link of somebody else's mail.</summary>
    [Test]
    public async Task MailAsync_WhenTheLinkCarriesASecret_ShouldMaskItInTheLogEverywhere()
    {
        await _Dispatcher.MailAsync(new IntegrationSettings { Type = IntegrationType.Smtp }, ["admin@example.com"], "Confirmer", "Un clic", [], null, new NotificationLink("x", "1", "/revocation/t0ken"), AppUser.System,
            "t0ken");

        await _Journal.Received(1).AddAsync(Arg.Is<NotificationDto>(n => n.Link != null && !n.Link.Contains("t0ken") && !n.Body!.Contains("t0ken")));
    }

    [Test]
    public async Task PersonalSend_WhenAPersonalWebhookIsSent_ShouldUseThePersonalClient()
    {
        var targets = new Targets();
        var dns = Substitute.For<IHostAddressResolver>();
        dns.ResolveAsync("hooks.example.org", Arg.Any<CancellationToken>()).Returns(["203.0.113.10"]);
        var languages = Substitute.For<ILanguageService>();
        languages.DefaultLanguage.Returns(Languages.French);
        var channels = new PersonalChannels(targets, _Dispatcher, Substitute.For<IAuditService>(), languages, TimeProvider.System, NullLogger<PersonalChannels>.Instance,
            Substitute.For<ISettingsService>(), dns);

        await channels.SendAsync(NotificationRoute.Webhook, "owner", "Alex", "test", () => new NotificationText("Sujet", "Corps"), null, AppUser.System);

        await _Sender.Received(1).SendAsync(Arg.Is("https://hooks.example.org/x"), Arg.Any<string?>(), Arg.Is("test"), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<bool>(),
            Arg.Any<string?>(), Arg.Is(true));
    }

    [Test]
    public async Task PersonalSend_WhenAnAdminWebhookIsSent_ShouldNotUseThePersonalClient()
    {
        await _Dispatcher.WebhookAsync(_Target, new WebhookMessage("test", "Sujet", "Corps", "", null, DateTimeOffset.UtcNow, null), null, AppUser.System);

        await _Sender.Received(1).SendAsync(Arg.Is("https://hooks.example.org/x"), Arg.Any<string?>(), Arg.Is("test"), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<bool>(),
            Arg.Any<string?>(), Arg.Is(false));
    }

    [Test]
    public async Task TestAsync_WhenTheDestinationCannotBeRead_ShouldSayTheTestFailedNotThatNothingIsSet()
    {
        var targets = new BrokenTargets();
        var languages = Substitute.For<ILanguageService>();
        languages.DefaultLanguage.Returns(Languages.French);
        var audit = Substitute.For<IAuditService>();
        var channels = new PersonalChannels(targets, _Dispatcher, audit, languages, TimeProvider.System, NullLogger<PersonalChannels>.Instance,
            Substitute.For<ISettingsService>(), Substitute.For<IHostAddressResolver>());
        var viewer = new BellViewer("owner", "u1@example.com", new HashSet<BellFamily>(), false, new ConnectivityViewer(false, new HashSet<string>(), false), null,
            new AppUser("u1", "u1@example.com", [], null, null));

        var result = await channels.TestAsync(viewer, NotificationRoute.Webhook, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.Not.Empty.And.Not.EqualTo(global::Entities.Resources.Messages.Notif_Dest_NotSet), "un échec, pas « pas de destination »");
            Assert.That(result.Message, Does.Not.Contain("base muette"), "jamais le détail technique");
        });
        Assert.That(targets.Recorded, Is.EqualTo(new[] { (NotificationRoute.Webhook, false) }), "l'essai en échec est noté sur la destination");
    }

    /// <summary>Destinations whose read fails (silent database); keeps the recorded attempts.</summary>
    private sealed class BrokenTargets : IPersonalTargets
    {
        public List<(NotificationRoute Route, bool Success)> Recorded { get; } = [];
        public Task<WebhookTarget?> WebhookAsync(string ownerId, CancellationToken ct) => throw new TimeoutException("base muette");
        public Task<PersonalTeamsUser?> TeamsAsync(string ownerId, CancellationToken ct) => throw new TimeoutException("base muette");
        public Task<IReadOnlySet<string>> OwnersAsync(NotificationRoute route, CancellationToken ct) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

        public Task RecordTestAsync(string ownerId, NotificationRoute route, bool success, string message, CancellationToken ct)
        {
            Recorded.Add((route, success));
            return Task.CompletedTask;
        }
    }

    /// <summary>Configured webhook destination of the person; the rest is not used.</summary>
    private sealed class Targets : IPersonalTargets
    {
        public Task<WebhookTarget?> WebhookAsync(string ownerId, CancellationToken ct) => Task.FromResult<WebhookTarget?>(_Target);
        public Task<PersonalTeamsUser?> TeamsAsync(string ownerId, CancellationToken ct) => Task.FromResult<PersonalTeamsUser?>(null);
        public Task<IReadOnlySet<string>> OwnersAsync(NotificationRoute route, CancellationToken ct) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task RecordTestAsync(string ownerId, NotificationRoute route, bool success, string message, CancellationToken ct) => Task.CompletedTask;
    }
}
