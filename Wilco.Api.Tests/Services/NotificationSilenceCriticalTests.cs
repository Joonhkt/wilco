using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Silence notifications" with "Let critical events through": a critical event goes out despite the silencing, the others do
/// not.</summary>
[TestFixture]
public sealed class NotificationSilenceCriticalTests
{
    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.Ordinal);

    private static (NotificationEvents Events, INotificationService Notifications) Build(bool criticalPass)
    {
        var notifications = Substitute.For<INotificationService>();
        var silences = Substitute.For<INotificationSilenceService>();
        silences.SilencedNamesAsync(Arg.Any<CancellationToken>()).Returns(Names("Paris"));
        silences.CriticalPassNamesAsync(Arg.Any<CancellationToken>()).Returns(criticalPass ? Names("Paris") : Names());
        var rules = Substitute.For<INotificationRulesService>();
        rules.RulesAsync(Arg.Any<CancellationToken>()).Returns(
            [.. NotificationCatalog.Effective([]).Select(r => r with { Immediate = true, Systems = [IntegrationType.Teams], Webhooks = ["ci"] })]);
        rules.Defaults.Returns(new NotificationDefaultsDto(1, 80, 30, 5));
        rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Teams]);
        rules.ReadyWebhooksAsync(Arg.Any<CancellationToken>()).Returns(["ci"]);
        return (new NotificationEvents(rules, notifications, silences, TimeProvider.System, NullLogger<NotificationEvents>.Instance), notifications);
    }

    private static NotificationOccurrence Occurrence(string eventId) => new(eventId, "Paris", "sujet-1", null, "Texte", null);

    [Test]
    public async Task RaiseAsync_WhenCriticalEventDuringASilenceThatLetsThemThrough_ShouldSend()
    {
        var (events, notifications) = Build(true);

        await events.RaiseAsync(Occurrence(NotificationCatalog.NodeOffline));

        await notifications.ReceivedWithAnyArgs(1).SendEventAsync(default!, default!, default, default!);
    }

    [Test]
    public async Task RaiseAsync_WhenCriticalEventDuringASilenceWithoutTheOption_ShouldSendNothing()
    {
        var (events, notifications) = Build(false);

        await events.RaiseAsync(Occurrence(NotificationCatalog.NodeOffline));

        await notifications.DidNotReceiveWithAnyArgs().SendEventAsync(default!, default!, default, default!);
    }

    [Test]
    public async Task RaiseAsync_WhenNonCriticalEventDuringASilenceThatLetsCriticalThrough_ShouldSendNothing()
    {
        var (events, notifications) = Build(true);

        await events.RaiseAsync(Occurrence(NotificationCatalog.BackupFailed));

        await notifications.DidNotReceiveWithAnyArgs().SendEventAsync(default!, default!, default, default!);
    }

    [Test]
    public void WithoutSilenced_WhenCriticalPassIsOn_ShouldKeepOnlyTheCriticalEventsOfThatDatacenter()
    {
        var occurrences = new[] { Occurrence(NotificationCatalog.NodeOffline), Occurrence(NotificationCatalog.BackupFailed) };

        var passing = NotificationEngineRules.WithoutSilenced(occurrences, Names("Paris"), Names("Paris"));
        var held = NotificationEngineRules.WithoutSilenced(occurrences, Names("Paris"), Names());

        Assert.Multiple(() =>
        {
            Assert.That(passing.Select(o => o.EventId), Is.EqualTo(new[] { NotificationCatalog.NodeOffline }));
            Assert.That(held, Is.Empty);
        });
    }

    [Test]
    public void FrozenKeys_WhenCriticalPassIsOn_ShouldFreezeTheNonCriticalStatesButNotTheCriticalOnes()
    {
        var critical = Occurrence(NotificationCatalog.NodeOffline).Key;
        var other = Occurrence(NotificationCatalog.BackupFailed).Key;

        var frozen = NotificationEngineRules.FrozenKeys([critical, other], Names(), Names([.. NotificationEngineRules.NonCriticalSources("Paris")]));

        Assert.That(frozen, Is.EqualTo(new[] { other }));
    }
}
