using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Default settings: a backup run with warnings arrives in the bell, without mail or Teams; the report of each run does not go
/// there.</summary>
[TestFixture]
public sealed class NotificationEventsBellTests
{
    private INotificationService _Notifications = null!;
    private IBellPosts _Posts = null!;
    private INotificationRulesService _Rules = null!;
    private NotificationEvents _Events = null!;

    [SetUp]
    public void SetUp()
    {
        _Notifications = Substitute.For<INotificationService>();
        _Posts = Substitute.For<IBellPosts>();
        _Rules = Substitute.For<INotificationRulesService>();
        _Rules.RulesAsync(Arg.Any<CancellationToken>()).Returns(NotificationCatalog.Effective([]));
        _Rules.Defaults.Returns(new NotificationDefaultsDto(1, 80, 30, 5));
        _Rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Smtp, IntegrationType.Teams]);
        _Rules.ReadyWebhooksAsync(Arg.Any<CancellationToken>()).Returns([]);
        var silences = Substitute.For<INotificationSilenceService>();
        silences.SilencedNamesAsync(Arg.Any<CancellationToken>()).Returns(new HashSet<string>(StringComparer.Ordinal) { "Muet" });
        _Events = new NotificationEvents(_Rules, _Notifications, silences, TimeProvider.System, NullLogger<NotificationEvents>.Instance, _Posts);
    }

    private static NotificationOccurrence Run(string eventId, string datacenter = "Paris") => new(eventId, datacenter, "passage-1", null, "Passage", null);

    [Test]
    public async Task RaiseAsync_WhenABackupRunEndsWithWarningsUnderTheDefaultRules_ShouldPostToTheBellOnly()
    {
        await _Events.RaiseAsync(Run(NotificationCatalog.BackupWarnings));

        await _Posts.Received(1).PostEventAsync(Arg.Is<NotificationOccurrence>(o => o.EventId == NotificationCatalog.BackupWarnings), Arg.Any<BellPostKind>(), false);
        await _Notifications.DidNotReceiveWithAnyArgs().SendEventAsync(default!, default!, default, default!);
    }

    [Test]
    public async Task RaiseWebhooksAsync_WhenTheRunSummaryIsRaisedUnderTheDefaultRules_ShouldNotPostToTheBell()
    {
        // The report of each run only goes through the webhooks (the run mail goes separately): never through the bell.
        await _Events.RaiseWebhooksAsync(Run(NotificationCatalog.BackupEach));
        Assert.That(NotificationEngineRules.ImmediateInBell(Run(NotificationCatalog.BackupEach), NotificationCatalog.Effective([]), new NotificationDefaultsDto(1, 80, 30, 5)), Is.False);

        await _Posts.DidNotReceiveWithAnyArgs().PostEventAsync(default!, default, default);
    }

    [Test]
    public async Task RaiseAsync_WhenTheWarningsLineIsUnticked_ShouldPostNothing()
    {
        _Rules.RulesAsync(Arg.Any<CancellationToken>()).Returns([.. NotificationCatalog.Effective([]).Select(r => r with { Immediate = false })]);

        await _Events.RaiseAsync(Run(NotificationCatalog.BackupWarnings));

        await _Posts.DidNotReceiveWithAnyArgs().PostEventAsync(default!, default, default);
    }

    [Test]
    public async Task RaiseAsync_WhenTheDatacenterIsSilenced_ShouldPostNothing()
    {
        await _Events.RaiseAsync(Run(NotificationCatalog.BackupWarnings, "Muet"));

        await _Posts.DidNotReceiveWithAnyArgs().PostEventAsync(default!, default, default);
    }
}
