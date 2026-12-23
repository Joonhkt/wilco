using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Silencing a datacenter's notifications also applies to one-off sends (backup run, maintenance…).</summary>
[TestFixture]
public sealed class NotificationEventsSilenceTests
{
    private INotificationService _Notifications = null!;
    private INotificationSilenceService _Silences = null!;
    private NotificationEvents _Events = null!;

    [SetUp]
    public void SetUp()
    {
        _Notifications = Substitute.For<INotificationService>();
        _Silences = Substitute.For<INotificationSilenceService>();
        _Silences.SilencedNamesAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>(StringComparer.Ordinal) { "Paris" });
        var rules = Substitute.For<INotificationRulesService>();
        rules.RulesAsync(Arg.Any<CancellationToken>()).Returns(
            [.. NotificationCatalog.Effective([]).Select(r => r with { Immediate = true, Systems = [IntegrationType.Teams], Webhooks = ["ci"] })]);
        rules.Defaults.Returns(new NotificationDefaultsDto(1, 80, 30, 5));
        rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Teams]);
        rules.ReadyWebhooksAsync(Arg.Any<CancellationToken>()).Returns(["ci"]);
        _Events = new NotificationEvents(rules, _Notifications, _Silences, TimeProvider.System, NullLogger<NotificationEvents>.Instance);
    }

    private static NotificationOccurrence Failed(string datacenter) => new(NotificationCatalog.BackupFailed, datacenter, "passage-1", null, "Passage en échec", null);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("IsSilencedAsync_WhenNoDatacenter_ShouldNeverBeSilenced", IsSilencedAsync_WhenNoDatacenter_ShouldNeverBeSilenced),
            ("RaiseAsync_WhenDatacenterIsSilenced_ShouldSendNothing", RaiseAsync_WhenDatacenterIsSilenced_ShouldSendNothing),
            ("RaiseAsync_WhenAnotherDatacenter_ShouldStillSend", RaiseAsync_WhenAnotherDatacenter_ShouldStillSend));

        async Task IsSilencedAsync_WhenNoDatacenter_ShouldNeverBeSilenced()
        {
            Assert.Multiple(async () =>
            {
                Assert.That(await _Events.IsSilencedAsync("", CancellationToken.None), Is.False);
                Assert.That(await _Events.IsSilencedAsync("Paris", CancellationToken.None), Is.True);
            });
        }

        async Task RaiseAsync_WhenDatacenterIsSilenced_ShouldSendNothing()
        {
            await _Events.RaiseAsync(Failed("Paris"));
            await _Events.RaiseWebhooksAsync(Failed("Paris"));

            await _Notifications.DidNotReceiveWithAnyArgs().SendEventAsync(default!, default!, default, default!);
            await _Notifications.DidNotReceiveWithAnyArgs().SendWebhooksAsync(default!, default!, default, default!);
        }

        async Task RaiseAsync_WhenAnotherDatacenter_ShouldStillSend()
        {
            await _Events.RaiseAsync(Failed("Lyon"));

            await _Notifications.ReceivedWithAnyArgs(1).SendEventAsync(default!, default!, default, default!);
            await _Notifications.ReceivedWithAnyArgs(1).SendWebhooksAsync(default!, default!, default, default!);
        }
    }

    /// <summary>
    ///     Without mail, Teams or webhook
    ///     configured, each kind meant for the bell still goes there (default rule "As soon as it happens").
    /// </summary>
    [TestCase(NotificationCatalog.AdminGranted)]
    [TestCase(NotificationCatalog.NodeOffline)]
    [TestCase(NotificationCatalog.ClientCheckFailed)]
    [TestCase(NotificationCatalog.VulnerabilityFixAvailable)]
    [TestCase(NotificationCatalog.TokenArming)]
    [TestCase(NotificationCatalog.PersonPending)]
    [TestCase(NotificationCatalog.BreakGlassLogin)]
    [TestCase(NotificationCatalog.Maintenance)]
    [TestCase(NotificationCatalog.AccessRequest)]
    [TestCase(NotificationCatalog.LocalLoginBlocked)]
    public async Task RaiseAsync_WhenNoChannelIsConfigured_ShouldStillReachTheBell(string eventId)
    {
        var rules = Substitute.For<INotificationRulesService>();
        rules.RulesAsync(Arg.Any<CancellationToken>()).Returns(NotificationCatalog.Effective([]));
        rules.Defaults.Returns(new NotificationDefaultsDto(1, 80, 30, 5));
        rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([]);
        rules.ReadyWebhooksAsync(Arg.Any<CancellationToken>()).Returns([]);
        var silences = Substitute.For<INotificationSilenceService>();
        silences.SilencedNamesAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>(StringComparer.Ordinal));
        var posts = Substitute.For<IBellPosts>();
        var events = new NotificationEvents(rules, Substitute.For<INotificationService>(), silences, TimeProvider.System, NullLogger<NotificationEvents>.Instance, posts);

        await events.RaiseAsync(new NotificationOccurrence(eventId, "Lyon", "sujet-1", null, "Texte", null));

        await posts.Received(1).PostEventAsync(Arg.Is<NotificationOccurrence>(o => o.EventId == eventId), Arg.Any<BellPostKind>(), Arg.Any<bool>());
    }
}
