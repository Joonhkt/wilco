using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NotificationPendingRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly NotificationDefaultsDto _Defaults = new(5, 80, 30, 5);
    private static readonly IntegrationType[] _Teams = [IntegrationType.Teams];
    private static readonly HashSet<string> _NoMaintenance = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DateTimeOffset> _NoSilence = new(StringComparer.Ordinal);

    private static IReadOnlyList<NotificationRuleDto> Rules(bool immediate = true, IReadOnlyList<IntegrationType>? systems = null) =>
        [.. NotificationCatalog.Effective([]).Select(r => r with { Immediate = immediate, Systems = systems ?? _Teams })];

    private static NotificationState State(string eventId, string subject, int minutes, DateTimeOffset? sent = null, string datacenter = "Paris") =>
        new($"{eventId}|{datacenter}|{subject}", eventId, _Now.AddMinutes(-minutes), _Now, sent);

    private static IReadOnlyList<NotificationPendingItemDto> Explain(NotificationState[] states, IReadOnlyList<NotificationRuleDto>? rules = null,
        IReadOnlySet<string>? maintenance = null, IReadOnlyDictionary<string, DateTimeOffset>? silences = null, IReadOnlyCollection<IntegrationType>? configured = null,
        bool bell = false) =>
        NotificationPendingRules.Explain(states, rules ?? Rules(), _Defaults, configured ?? _Teams, [], maintenance ?? _NoMaintenance, silences ?? _NoSilence, _Now, bell);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithNames_WhenALabEnvironmentId_ShouldShowItsName", () =>
            {
                var at = DateTimeOffset.UnixEpoch;
                var items = NotificationPendingRules.WithNames([new NotificationPendingItemDto("labo-expiring", "l", "Labo", "0230", at, NotificationPendingReason.Sent),
                    new NotificationPendingItemDto("tasks-failed", "t", "Labo", "0230", at, NotificationPendingReason.Sent)], "labo-expiring",
                    new Dictionary<string, string> { ["0230"] = "env-test" });
                Assert.That(items.Select(i => i.Subject), Is.EqualTo(new[] { "env-test", "0230" }));
            }),
            ("Explain_WhenDatacenterCut_ShouldGiveEndOfCut", Explain_WhenDatacenterCut_ShouldGiveEndOfCut),
            ("Explain_WhenNodeOfflineShorterThanDuration_ShouldWaitWithMinutes", Explain_WhenNodeOfflineShorterThanDuration_ShouldWaitWithMinutes),
            ("Explain_WhenAlreadySent_ShouldGiveSendTime", Explain_WhenAlreadySent_ShouldGiveSendTime),
            ("Explain_WhenMixed_ShouldListUnsentFirstThenOldest", Explain_WhenMixed_ShouldListUnsentFirstThenOldest),
            ("Explain_WhenStorageNodeInMaintenance_ShouldSayMaintenance", Explain_WhenStorageNodeInMaintenance_ShouldSayMaintenance),
            ("Explain_WhenNodeOfflineToo_ShouldMuteItsUpdates", Explain_WhenNodeOfflineToo_ShouldMuteItsUpdates),
            ("Explain_WhenSharedStorageFull_ShouldNotBeMutedByNodeMaintenance", Explain_WhenSharedStorageFull_ShouldNotBeMutedByNodeMaintenance),
            ("Explain_WhenCutAlreadyOver_ShouldIgnoreIt", Explain_WhenCutAlreadyOver_ShouldIgnoreIt),
            ("Explain_WhenNodeOfflineLongEnough_ShouldGoAtNextPass", Explain_WhenNodeOfflineLongEnough_ShouldGoAtNextPass),
            ("Explain_WhenImmediateUnchecked_ShouldSayNotImmediate", Explain_WhenImmediateUnchecked_ShouldSayNotImmediate),
            ("Explain_WhenSystemNotConfigured_ShouldSayNoSystem", Explain_WhenSystemNotConfigured_ShouldSayNoSystem),
            ("Explain_WhenEventUnknown_ShouldSkipIt", Explain_WhenEventUnknown_ShouldSkipIt),
            ("Pending_WhenBellReachable_ShouldNotSayNoSystem", Pending_WhenBellReachable_ShouldNotSayNoSystem),
            ("Pending_WhenBellReachableWithoutImmediate_ShouldNotSayNotImmediate", Pending_WhenBellReachableWithoutImmediate_ShouldNotSayNotImmediate),
            ("Pending_WhenBellNotWired_ShouldKeepNoSystem", Pending_WhenBellNotWired_ShouldKeepNoSystem));

        void Explain_WhenDatacenterCut_ShouldGiveEndOfCut()
        {
            var until = _Now.AddHours(2);
            var item = Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], silences: new Dictionary<string, DateTimeOffset> { ["Paris"] = until }).Single();

            Assert.Multiple(() =>
            {
                Assert.That(item.Reason, Is.EqualTo(NotificationPendingReason.DatacenterCut));
                Assert.That(item.Until, Is.EqualTo(until));
            });
        }

        void Explain_WhenNodeOfflineShorterThanDuration_ShouldWaitWithMinutes()
        {
            var item = Explain([State(NotificationCatalog.NodeOffline, "pve1", 3)]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(item.Reason, Is.EqualTo(NotificationPendingReason.WaitingDuration));
                Assert.That((item.Minutes, item.ThresholdMinutes), Is.EqualTo((3, 5)));
            });
        }

        void Explain_WhenAlreadySent_ShouldGiveSendTime()
        {
            var item = Explain([State(NotificationCatalog.NodeOffline, "pve1", 30, _Now.AddMinutes(-20))]).Single();

            Assert.Multiple(() =>
            {
                Assert.That(item.Reason, Is.EqualTo(NotificationPendingReason.Sent));
                Assert.That(item.SentAt, Is.EqualTo(_Now.AddMinutes(-20)));
            });
        }

        void Explain_WhenMixed_ShouldListUnsentFirstThenOldest()
        {
            var items = Explain([State(NotificationCatalog.NodeOffline, "pve1", 60, _Now.AddMinutes(-50)), State(NotificationCatalog.NodeOffline, "pve2", 3),
                State(NotificationCatalog.NodeOffline, "pve3", 20)]);

            Assert.That(items.Select(i => i.Subject), Is.EqualTo(new[] { "pve3", "pve2", "pve1" }));
        }

        void Explain_WhenStorageNodeInMaintenance_ShouldSayMaintenance()
        {
            var maintenance = new HashSet<string>(StringComparer.Ordinal) { "Paris|pve2" };

            Assert.That(Explain([State(NotificationCatalog.StorageFull, "pve2/local", 30)], maintenance: maintenance).Single().Reason, Is.EqualTo(NotificationPendingReason.Maintenance));
        }

        void Explain_WhenNodeOfflineToo_ShouldMuteItsUpdates()
        {
            var items = Explain([State(NotificationCatalog.NodeOffline, "pve1", 30, _Now), State(NotificationCatalog.UpdatesPending, "pve1", 30)]);

            Assert.That(items.Single(i => i.EventId == NotificationCatalog.UpdatesPending).Reason, Is.EqualTo(NotificationPendingReason.NodeOffline));
        }

        void Explain_WhenSharedStorageFull_ShouldNotBeMutedByNodeMaintenance()
        {
            var maintenance = new HashSet<string>(StringComparer.Ordinal) { "Paris|ceph" };

            Assert.That(Explain([State(NotificationCatalog.StorageFull, "ceph", 30)], maintenance: maintenance).Single().Reason, Is.EqualTo(NotificationPendingReason.NextPass));
        }

        void Explain_WhenCutAlreadyOver_ShouldIgnoreIt() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], silences: new Dictionary<string, DateTimeOffset> { ["Paris"] = _Now.AddMinutes(-1) })
                .Single().Reason, Is.EqualTo(NotificationPendingReason.NextPass));

        void Explain_WhenNodeOfflineLongEnough_ShouldGoAtNextPass() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 6)]).Single().Reason, Is.EqualTo(NotificationPendingReason.NextPass));

        void Explain_WhenImmediateUnchecked_ShouldSayNotImmediate() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], Rules(false)).Single().Reason, Is.EqualTo(NotificationPendingReason.NotImmediate));

        void Explain_WhenSystemNotConfigured_ShouldSayNoSystem() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], configured: [IntegrationType.Smtp]).Single().Reason, Is.EqualTo(NotificationPendingReason.NoSystem));

        // The engine counts the bell as reachable: "As soon as it happens" rule with a system checked, or a Health finding of the Backups family.
        void Pending_WhenBellReachable_ShouldNotSayNoSystem() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], configured: [IntegrationType.Smtp], bell: true).Single().Reason,
                Is.EqualTo(NotificationPendingReason.NextPass), "Teams coché mais non réglé : la cloche reçoit quand même");

        void Pending_WhenBellReachableWithoutImmediate_ShouldNotSayNotImmediate()
        {
            var rules = NotificationCatalog.Effective([]).Select(r => r.EventId == NotificationCatalog.BackupMissed ? r with { Immediate = false, Health = true, Systems = [] } : r).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(Explain([State(NotificationCatalog.BackupMissed, "job", 30)], rules, bell: true).Single().Reason, Is.EqualTo(NotificationPendingReason.NextPass));
                Assert.That(Explain([State(NotificationCatalog.BackupMissed, "job", 30)], rules).Single().Reason, Is.EqualTo(NotificationPendingReason.NotImmediate));
            });
        }

        void Pending_WhenBellNotWired_ShouldKeepNoSystem() =>
            Assert.That(Explain([State(NotificationCatalog.NodeOffline, "pve1", 30)], configured: [IntegrationType.Smtp]).Single().Reason, Is.EqualTo(NotificationPendingReason.NoSystem));

        void Explain_WhenEventUnknown_ShouldSkipIt() =>
            Assert.That(Explain([new NotificationState("inconnu|Paris|x", "inconnu", _Now, _Now, null)]), Is.Empty);
    }
}
