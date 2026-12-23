using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NotificationEngineRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly NotificationDefaultsDto _Defaults = new(1, 80, 30, 5);
    private static readonly IntegrationType[] _Configured = [IntegrationType.Teams];
    private static readonly HashSet<string> _NoMaintenance = new(StringComparer.Ordinal);

    private static IReadOnlyList<NotificationRuleDto> Rules() =>
        [.. NotificationCatalog.Effective([]).Select(r => r with { Immediate = true, Systems = [IntegrationType.Teams] })];

    private static NotificationOccurrence Offline(string node = "pve1") =>
        new(NotificationCatalog.NodeOffline, "Paris", node, node, $"Nœud {node} hors ligne", null);

    private static NotificationOccurrence Storage(int percent, string? node = null) =>
        new(NotificationCatalog.StorageFull, "Paris", "ceph", node, "ceph", null, percent);

    private static NotificationStep Step(IReadOnlyCollection<NotificationState> states, params NotificationOccurrence[] occurrences) =>
        NotificationEngineRules.Step(states, occurrences, Rules(), _Defaults, _Configured, _NoMaintenance, _Now);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("BoundSubject_WhenTitleCarriesLongCauses_ShouldKeepOneShortLineAndCutOnACause", BoundSubject_WhenTitleCarriesLongCauses_ShouldKeepOneShortLineAndCutOnACause),
            ("BoundSubject_WhenShortOrMultiline_ShouldOnlyJoinTheLines", BoundSubject_WhenShortOrMultiline_ShouldOnlyJoinTheLines),
            ("Texts_WhenTheTitleCarriesLongCauses_ShouldBoundTheSubjectAndKeepTheFullTitleInTheBody", Texts_WhenTheTitleCarriesLongCauses_ShouldBoundTheSubjectAndKeepTheFullTitleInTheBody),
            ("FindingSubject_WhenStorageInactiveAndDirectReadUnderThreshold_ShouldKeepBothAndSendTheInactiveOne", FindingSubject_WhenStorageInactiveAndDirectReadUnderThreshold_ShouldKeepBothAndSendTheInactiveOne),
            ("Step_WhenAnEventSourceIsFrozen_ShouldNotSendRecoveredForIt", Step_WhenAnEventSourceIsFrozen_ShouldNotSendRecoveredForIt),
            ("Step_WhenRuleChoosesWebhooks_ShouldSendToTheReadyOnesEvenWithoutAnyOtherSystem", Step_WhenRuleChoosesWebhooks_ShouldSendToTheReadyOnesEvenWithoutAnyOtherSystem),
            ("Step_WhenNoChosenSystemIsConfigured_ShouldStillPlanTheSendForTheBell", Step_WhenNoChosenSystemIsConfigured_ShouldStillPlanTheSendForTheBell),
            ("Step_WhenBackupFindingsKeepTheirDefaultRules_ShouldPlanTheSendForTheBell", Step_WhenBackupFindingsKeepTheirDefaultRules_ShouldPlanTheSendForTheBell),
            ("Step_WhenANotifiedHealthAlertIsIgnored_ShouldNeverSendRecovered", Step_WhenANotifiedHealthAlertIsIgnored_ShouldNeverSendRecovered),
            ("Step_WhenEventStillRunsAfterReminderDelay_ShouldRemindThenWaitAgain", Step_WhenEventStillRunsAfterReminderDelay_ShouldRemindThenWaitAgain),
            ("Step_WhenSentEventEnded_ShouldSendRecoveredOnceWithDuration", Step_WhenSentEventEnded_ShouldSendRecoveredOnceWithDuration),
            ("Step_WhenTheEventEndedDuringALongPauseOfTheRules_ShouldTellItsRealDuration", Step_WhenTheEventEndedDuringALongPauseOfTheRules_ShouldTellItsRealDuration),
            ("ImmediateWebhooks_WhenPunctualEventRuleIsTicked_ShouldNameItsReadyWebhooks", ImmediateWebhooks_WhenPunctualEventRuleIsTicked_ShouldNameItsReadyWebhooks),
            ("Step_WhenNodeOfflineLongerThanDuration_ShouldSendOnceThenNeverAgain", Step_WhenNodeOfflineLongerThanDuration_ShouldSendOnceThenNeverAgain),
            ("WithoutSilenced_WhenADatacenterIsSilenced_ShouldDropItsEventsEvenWithoutNode", WithoutSilenced_WhenADatacenterIsSilenced_ShouldDropItsEventsEvenWithoutNode),
            ("Step_WhenEndedEventWasNeverSentOrRecoveryIsOff_ShouldNotSendRecovered", Step_WhenEndedEventWasNeverSentOrRecoveryIsOff_ShouldNotSendRecovered),
            ("Step_WhenNodeJustWentOffline_ShouldWaitForDuration", Step_WhenNodeJustWentOffline_ShouldWaitForDuration),
            ("Step_WhenReminderIsZeroOrDelayNotReached_ShouldNotRemind", Step_WhenReminderIsZeroOrDelayNotReached_ShouldNotRemind),
            ("Step_WhenStorageBelowThreshold_ShouldNotTrackIt", Step_WhenStorageBelowThreshold_ShouldNotTrackIt),
            ("Step_WhenNodeOffline_ShouldMuteOtherEventsOfThatNode", Step_WhenNodeOffline_ShouldMuteOtherEventsOfThatNode),
            ("FrozenKeys_WhenOnlyTheUpdatesOfADatacenterAreUnread_ShouldFreezeOnlyThoseEvents", FrozenKeys_WhenOnlyTheUpdatesOfADatacenterAreUnread_ShouldFreezeOnlyThoseEvents),
            ("FrozenKeys_WhenANodeIsOffline_ShouldFreezeItsLocalStoragesAndUpdatesButNotOtherNodes", FrozenKeys_WhenANodeIsOffline_ShouldFreezeItsLocalStoragesAndUpdatesButNotOtherNodes),
            ("FrozenKeys_WhenADockerHostThrowsWhileRead_ShouldFreezeItsUnreadableEventToo", FrozenKeys_WhenADockerHostThrowsWhileRead_ShouldFreezeItsUnreadableEventToo),
            ("FrozenKeys_WhenOneDockerHostIsUnread_ShouldFreezeThatHostOnly", FrozenKeys_WhenOneDockerHostIsUnread_ShouldFreezeThatHostOnly),
            ("Step_WhenNodeInMaintenance_ShouldMuteItsEvents", Step_WhenNodeInMaintenance_ShouldMuteItsEvents),
            ("Immediate_WhenRuleUnticked_ShouldSendNowhere", Immediate_WhenRuleUnticked_ShouldSendNowhere),
            ("FrozenKeys_WhenOneClientIsInItsWindow_ShouldNotFreezeAnotherClientWhoseCodeStartsTheSame", FrozenKeys_WhenOneClientIsInItsWindow_ShouldNotFreezeAnotherClientWhoseCodeStartsTheSame),
            ("FrozenKeys_WhenADatacenterIsUnread_ShouldFreezeAllItsEvents", FrozenKeys_WhenADatacenterIsUnread_ShouldFreezeAllItsEvents),
            ("SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour (NotificationSilenceChoice.OneHour, 14, 15, 0)", () => SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour(NotificationSilenceChoice.OneHour, 14, 15, 0)),
            ("SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour (NotificationSilenceChoice.FourHours, 14, 18, 0)", () => SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour(NotificationSilenceChoice.FourHours, 14, 18, 0)),
            ("SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour (NotificationSilenceChoice.UntilEight, 14, 8, 1)", () => SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour(NotificationSilenceChoice.UntilEight, 14, 8, 1)),
            ("SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour (NotificationSilenceChoice.UntilEight, 3, 8, 0)", () => SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour(NotificationSilenceChoice.UntilEight, 3, 8, 0)),
            ("StorageFullText_WhenNotShared_ShouldNameTheNode", StorageFullText_WhenNotShared_ShouldNameTheNode),
            ("Step_WhenEventEnded_ShouldDropItsState", Step_WhenEventEnded_ShouldDropItsState),
            ("Step_WhenChosenSystemNotConfigured_ShouldNotSend", Step_WhenChosenSystemNotConfigured_ShouldNotSend),
            ("Immediate_WhenRuleTicked_ShouldReturnChosenConfiguredSystems", Immediate_WhenRuleTicked_ShouldReturnChosenConfiguredSystems),
            ("Immediate_WhenCountBelowThreshold_ShouldWait (4, false)", () => Immediate_WhenCountBelowThreshold_ShouldWait(4, false)),
            ("Immediate_WhenCountBelowThreshold_ShouldWait (5, true)", () => Immediate_WhenCountBelowThreshold_ShouldWait(5, true)),
            ("HiddenHealthChecks_WhenHealthUnticked_ShouldHideItsChecks", HiddenHealthChecks_WhenHealthUnticked_ShouldHideItsChecks),
            ("SilenceEnd_WhenLongerThanTheMaximum_ShouldStopAtTheMaximum", SilenceEnd_WhenLongerThanTheMaximum_ShouldStopAtTheMaximum),
            ("Silenced_WhenTheEndIsPast_ShouldKeepOnlyTheOngoingSilences", Silenced_WhenTheEndIsPast_ShouldKeepOnlyTheOngoingSilences),
            ("Immediate_WhenUnknownEvent_ShouldSendNowhere", Immediate_WhenUnknownEvent_ShouldSendNowhere),
            ("LaboExpiring_WhenBuiltAtAnotherTime_ShouldSayTheDaysLeftOfThatTime", LaboExpiring_WhenBuiltAtAnotherTime_ShouldSayTheDaysLeftOfThatTime),
            ("DaysLeft_WhenDeadlineInHours_ShouldRoundUp (-5, 0)", () => DaysLeft_WhenDeadlineInHours_ShouldRoundUp(-5, 0)),
            ("DaysLeft_WhenDeadlineInHours_ShouldRoundUp (1, 1)", () => DaysLeft_WhenDeadlineInHours_ShouldRoundUp(1, 1)),
            ("DaysLeft_WhenDeadlineInHours_ShouldRoundUp (25, 2)", () => DaysLeft_WhenDeadlineInHours_ShouldRoundUp(25, 2)),
            ("Reached_WhenValueAgainstThreshold_ShouldCompareByKind (NotificationThresholdKind.Fill, 80, 79, false)", () => Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind.Fill, 80, 79, false)),
            ("Reached_WhenValueAgainstThreshold_ShouldCompareByKind (NotificationThresholdKind.Fill, 80, 80, true)", () => Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind.Fill, 80, 80, true)),
            ("Reached_WhenValueAgainstThreshold_ShouldCompareByKind (NotificationThresholdKind.Deadline, 30, 31, false)", () => Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind.Deadline, 30, 31, false)),
            ("Reached_WhenValueAgainstThreshold_ShouldCompareByKind (NotificationThresholdKind.Deadline, 30, 12, true)", () => Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind.Deadline, 30, 12, true)),
            ("Reached_WhenValueAgainstThreshold_ShouldCompareByKind (NotificationThresholdKind.Count, 5, 4, false)", () => Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind.Count, 5, 4, false)));

        void BoundSubject_WhenTitleCarriesLongCauses_ShouldKeepOneShortLineAndCutOnACause()
        {
            var subject = "[Wilco] Nocturne · Paris : 4 en échec · compta2 (VM 112) : disque plein ; crm (VM 118) : plus de place sur le stockage ; ad1 (VM 101) : "
                          + new string('x', 200);

            var bounded = NotificationEngineRules.BoundSubject(subject);

            Assert.Multiple(() =>
            {
                Assert.That(bounded.Length, Is.LessThanOrEqualTo(NotificationEngineRules.SubjectLength));
                Assert.That(bounded, Does.StartWith("[Wilco] Nocturne · Paris : 4 en échec · compta2 (VM 112) : disque plein"));
                Assert.That(bounded, Does.EndWith(".").And.Not.Contain("xxx").And.Not.Contain("ad1"), "coupé avant la cause qui ne tient pas, jamais au milieu d'elle");
            });
        }

        void Texts_WhenTheTitleCarriesLongCauses_ShouldBoundTheSubjectAndKeepTheFullTitleInTheBody()
        {
            var title = "Nocturne · Paris : 3 en échec · " + string.Join(" ; ", Enumerable.Range(1, 3).Select(i => $"vm{i} (VM {i}) : " + new string('c', 90)));

            var texts = global::Wilco.Api.Services.NotificationEvents.Texts(new NotificationOccurrence(NotificationCatalog.BackupFailed, "Paris", "k", null, title, null));

            Assert.Multiple(() =>
            {
                Assert.That(texts.Subject.Length, Is.LessThanOrEqualTo(NotificationEngineRules.SubjectLength));
                Assert.That(texts.Body, Does.Contain(title), "toutes les causes sont dans le corps du mail");
            });
        }

        void BoundSubject_WhenShortOrMultiline_ShouldOnlyJoinTheLines()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NotificationEngineRules.BoundSubject("[Wilco] Nœud pve1 hors ligne"), Is.EqualTo("[Wilco] Nœud pve1 hors ligne"));
                Assert.That(NotificationEngineRules.BoundSubject("[Wilco] Passage\r\n en échec\n"), Is.EqualTo("[Wilco] Passage en échec"), "jamais deux lignes dans un objet");
                Assert.That(NotificationEngineRules.BoundSubject(new string('a', 300)).Length, Is.EqualTo(NotificationEngineRules.SubjectLength));
            });
        }

        void FindingSubject_WhenStorageInactiveAndDirectReadUnderThreshold_ShouldKeepBothAndSendTheInactiveOne()
        {
            var direct = new NotificationOccurrence(NotificationCatalog.StorageFull, "DC", "nas-demo1", null, "nas-demo1 à 40 %", null, 40);
            var inactive = new NotificationOccurrence(NotificationCatalog.StorageFull, "DC", NotificationEngineRules.FindingSubject("shared-storage-inactive", "nas-demo1"), null,
                "nas-demo1 inactif sur pve2", null);
            var alreadyFull = new NotificationState(NotificationCatalog.StorageFull + "|DC|nas-demo1", NotificationCatalog.StorageFull, _Now.AddHours(-2), _Now.AddHours(-1), _Now.AddHours(-2));

            var step = Step([alreadyFull], direct, inactive);
            var ended = new NotificationState(inactive.Key, NotificationCatalog.StorageFull, _Now.AddMinutes(-30), _Now.AddMinutes(-1), _Now.AddMinutes(-29));
            var recovered = Step([ended], true, 0).Sends.Single().Occurrence.Title.ToString();

            Assert.Multiple(() =>
            {
                Assert.That(recovered, Does.Contain("nas-demo1").And.Contain(global::Entities.Resources.Messages.Notif_Event_StockagePartageInactif).And.Not.Contain("inactif/"));
                Assert.That(step.Sends.Select(s => s.Occurrence.Key), Is.EqualTo(new[] { inactive.Key }));
                Assert.That(NotificationEngineRules.FindingSubject("ceph-capacity", "ceph"), Is.EqualTo("ceph"));
                Assert.That(NotificationEngineRules.FindingSubject("pbs-datastore-full", null), Is.EqualTo("pbs-datastore-full"));
            });
        }

        void Step_WhenAnEventSourceIsFrozen_ShouldNotSendRecoveredForIt()
        {
            var sent = new NotificationState("updates-pending|Paris|pve1", NotificationCatalog.UpdatesPending, _Now.AddHours(-3), _Now.AddMinutes(-5), _Now.AddHours(-3));
            var unreadSources = new HashSet<string>(StringComparer.Ordinal) { NotificationEngineRules.SourcePrefix(NotificationCatalog.UpdatesPending, "Paris") };
            var frozen = NotificationEngineRules.FrozenKeys([sent.Key], new HashSet<string>(StringComparer.Ordinal), unreadSources);

            // Like the caller: frozen states are not passed to the engine, so no "Recovered" can come out of it.
            var step = NotificationEngineRules.Step([sent], [], Rules(), _Defaults, _Configured, _NoMaintenance, _Now, recovery: true);
            var guarded = NotificationEngineRules.Step([.. new[] { sent }.Where(s => !frozen.Contains(s.Key))], [], Rules(), _Defaults, _Configured, _NoMaintenance, _Now,
                recovery: true);

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends.Count(x => x.Recovered), Is.EqualTo(1), "sans gel : l'événement disparu est rétabli");
                Assert.That(guarded.Sends, Is.Empty, "source illisible : rien n'est rétabli");
            });
        }

        // Default settings: a VM without backup and an almost full PBS datastore reach the bell (Backups family), without mail or Teams;
        // the "Health" row unchecked by the administrator removes them, and findings of another family stay on Health only.
        void Step_WhenBackupFindingsKeepTheirDefaultRules_ShouldPlanTheSendForTheBell()
        {
            var defaults = NotificationCatalog.Effective([]);
            NotificationOccurrence[] found =
            [
                new(NotificationCatalog.VmNoBackup, "Paris", "backups-missing", null, "VM 101 sans sauvegarde", null),
                new(NotificationCatalog.PbsFullSoon, "Paris", "pbs1", null, "Datastore pbs1 plein dans 5 j", null),
                new(NotificationCatalog.TaskFailed, "Paris", "tasks-failed", null, "Tâche en échec", null)
            ];
            var step = NotificationEngineRules.Step([], found, defaults, _Defaults, [], _NoMaintenance, _Now, bell: true);
            var withoutHealth = NotificationEngineRules.Step([], found, [.. defaults.Select(r => r with { Health = false })], _Defaults, [], _NoMaintenance, _Now, bell: true);
            var withoutBell = NotificationEngineRules.Step([], found, defaults, _Defaults, [], _NoMaintenance, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends.Select(s => s.Occurrence.EventId), Is.EquivalentTo(new[] { NotificationCatalog.VmNoBackup, NotificationCatalog.PbsFullSoon }));
                Assert.That(step.Sends.All(s => s.Targets.Count == 0), Is.True, "la cloche seulement, aucun système");
                Assert.That(withoutHealth.Sends, Is.Empty, "ligne Santé décochée : rien");
                Assert.That(withoutBell.Sends, Is.Empty, "sans cloche : comme avant");
            });
        }

        // The bell and the channels chosen by each person do not depend on a configured mail service or Teams.
        void Step_WhenNoChosenSystemIsConfigured_ShouldStillPlanTheSendForTheBell()
        {
            var bell = NotificationEngineRules.Step([], [Storage(95)], Rules(), _Defaults, [], _NoMaintenance, _Now, bell: true);
            var none = NotificationEngineRules.Step([], [Storage(95)], Rules(), _Defaults, [], _NoMaintenance, _Now);
            var off = NotificationEngineRules.Step([], [Storage(95)], [.. Rules().Select(r => r with { Immediate = false })], _Defaults, [], _NoMaintenance, _Now, bell: true);

            Assert.Multiple(() =>
            {
                Assert.That(bell.Sends.Single().Targets, Is.Empty, "prévu pour la cloche, aucun système");
                Assert.That(bell.States.Single().SentAt, Is.EqualTo(_Now));
                Assert.That(none.Sends, Is.Empty, "sans cloche : comme avant");
                Assert.That(off.Sends, Is.Empty, "règle sans « Dès qu'il arrive » : rien");
            });
        }

        // An ignored Health alert is not "recovered" (nothing was fixed); reactivated and still there, it starts again as new.
        void Step_WhenANotifiedHealthAlertIsIgnored_ShouldNeverSendRecovered()
        {
            var sent = new NotificationState("storage-full|Paris|ceph", NotificationCatalog.StorageFull, _Now.AddHours(-3), _Now.AddMinutes(-5), _Now.AddHours(-3));
            var ignored = new HashSet<string>(StringComparer.Ordinal) { sent.Key };

            var step = NotificationEngineRules.Step([sent], [], Rules(), _Defaults, _Configured, _NoMaintenance, _Now, recovery: true, ignored: ignored);
            var back = NotificationEngineRules.Step(step.States, [Storage(95)], Rules(), _Defaults, _Configured, _NoMaintenance, _Now.AddHours(1), recovery: true);

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends, Is.Empty, "ignorée : pas de « Rétabli »");
                Assert.That(step.States, Is.Empty, "son état est oublié");
                Assert.That(back.Sends.Single() is { Recovered: false, Reminder: false }, Is.True, "réactivée et toujours là : notifiée de nouveau");
            });
        }

        void Step_WhenRuleChoosesWebhooks_ShouldSendToTheReadyOnesEvenWithoutAnyOtherSystem()
        {
            var rules = NotificationCatalog.Effective([]).Select(r => r with { Immediate = true, Systems = [], Webhooks = ["ci", "ci", "coupe"] }).ToList();

            var step = NotificationEngineRules.Step([], [Storage(95)], rules, _Defaults, [], _NoMaintenance, _Now, ["ci"]);
            var none = NotificationEngineRules.Step([], [Storage(95)], rules, _Defaults, [], _NoMaintenance, _Now, []);

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends.Single().Webhooks, Is.EqualTo(new[] { "ci" }), "le webhook coupé n'est pas prêt ; pas de doublon");
                Assert.That(step.Sends.Single().Targets, Is.Empty);
                Assert.That(none.Sends, Is.Empty, "ni système ni webhook prêt : rien ne part");
                Assert.That(none.States, Has.Count.EqualTo(1), "l'événement reste suivi");
                Assert.That(NotificationCatalog.Effective(rules)[0].Webhooks, Is.EqualTo(new[] { "ci", "coupe" }));
            });
        }

        void Step_WhenEventStillRunsAfterReminderDelay_ShouldRemindThenWaitAgain()
        {
            var state = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddHours(-7), _Now, _Now.AddHours(-6));

            var first = Step([state], false, 6, Offline());
            var second = Step(first.States, false, 6, Offline());

            Assert.Multiple(() =>
            {
                Assert.That(first.Sends.Single().Reminder, Is.True);
                Assert.That(first.Sends.Single().Occurrence.Title.ToString(), Does.Contain("7 h"));
                Assert.That(first.States.Single().FirstSeen, Is.EqualTo(state.FirstSeen));
                Assert.That(second.Sends, Is.Empty);
            });
        }

        void Step_WhenSentEventEnded_ShouldSendRecoveredOnceWithDuration()
        {
            var state = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddMinutes(-12), _Now.AddMinutes(-1), _Now.AddMinutes(-11));

            var step = Step([state], true, 0);

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends.Single().Recovered, Is.True);
                Assert.That(step.Sends.Single().Targets, Is.EqualTo(new[] { IntegrationType.Teams }));
                Assert.That(step.Sends.Single().Occurrence.Title.ToString(), Does.Contain("pve1").And.Contain("11 min"), "de la première à la dernière fois vu");
                Assert.That(Step(step.States, true, 0).Sends, Is.Empty);
            });
        }

        void Step_WhenTheEventEndedDuringALongPauseOfTheRules_ShouldTellItsRealDuration()
        {
            var state = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddDays(-2).AddMinutes(-30), _Now.AddDays(-2), _Now.AddDays(-2).AddMinutes(-29));

            var title = Step([state], true, 0).Sends.Single().Occurrence.Title.ToString();

            Assert.That(title, Does.Contain("30 min").And.Not.Contain("2 j"));
        }

        void ImmediateWebhooks_WhenPunctualEventRuleIsTicked_ShouldNameItsReadyWebhooks()
        {
            var rules = NotificationCatalog.Effective([]).Select(r => r with { Immediate = r.EventId == NotificationCatalog.ApiToken, Webhooks = ["ci"] }).ToList();
            NotificationOccurrence Occurrence(string id) => new(id, "", "42", null, "Jeton créé", "/audit");

            Assert.Multiple(() =>
            {
                Assert.That(NotificationEngineRules.ImmediateWebhooks(Occurrence(NotificationCatalog.ApiToken), rules, _Defaults, ["ci"]), Is.EqualTo(new[] { "ci" }));
                Assert.That(NotificationEngineRules.ImmediateWebhooks(Occurrence(NotificationCatalog.Maintenance), rules, _Defaults, ["ci"]), Is.Empty,
                    "« Dès qu'il arrive » décoché");
                Assert.That(NotificationEngineRules.ImmediateWebhooks(Occurrence("inconnu"), rules, _Defaults, ["ci"]), Is.Empty);
            });
        }

        void Step_WhenNodeOfflineLongerThanDuration_ShouldSendOnceThenNeverAgain()
        {
            var key = Offline().Key;
            var first = Step([new NotificationState(key, NotificationCatalog.NodeOffline, _Now.AddMinutes(-2), _Now.AddMinutes(-1), null)], Offline());
            var second = Step(first.States, Offline());

            Assert.Multiple(() =>
            {
                Assert.That(first.Sends.Single().Targets, Is.EqualTo(new[] { IntegrationType.Teams }));
                Assert.That(second.Sends, Is.Empty);
            });
        }

        void WithoutSilenced_WhenADatacenterIsSilenced_ShouldDropItsEventsEvenWithoutNode()
        {
            var occurrences = new[]
            {
                new NotificationOccurrence(NotificationCatalog.NodeOffline, "prod", "pve1", "pve1", "pve1", null),
                new NotificationOccurrence("health.quorum", "prod", "quorum", null, "quorum", null),
                new NotificationOccurrence(NotificationCatalog.NodeOffline, "labo", "pve9", "pve9", "pve9", null)
            };

            var result = NotificationEngineRules.WithoutSilenced(occurrences, new HashSet<string>(StringComparer.Ordinal) { "prod" });

            Assert.That(result.Select(o => o.Subject), Is.EqualTo(new[] { "pve9" }));
        }

        void Step_WhenEndedEventWasNeverSentOrRecoveryIsOff_ShouldNotSendRecovered()
        {
            var unsent = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddMinutes(-5), _Now, null);
            var sent = unsent with { SentAt = _Now.AddMinutes(-4) };

            Assert.Multiple(() =>
            {
                Assert.That(Step([unsent], true, 0).Sends, Is.Empty);
                Assert.That(Step([sent], false, 0).Sends, Is.Empty);
            });
        }

        void Step_WhenNodeJustWentOffline_ShouldWaitForDuration()
        {
            var step = Step([], Offline());

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends, Is.Empty);
                Assert.That(step.States.Single().FirstSeen, Is.EqualTo(_Now));
            });
        }

        void Step_WhenReminderIsZeroOrDelayNotReached_ShouldNotRemind()
        {
            var state = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddHours(-7), _Now, _Now.AddHours(-5));

            Assert.Multiple(() =>
            {
                Assert.That(Step([state], false, 0, Offline()).Sends, Is.Empty);
                Assert.That(Step([state], false, 6, Offline()).Sends, Is.Empty);
            });
        }

        void Step_WhenStorageBelowThreshold_ShouldNotTrackIt()
        {
            // "Storage full": 85% by default on its row.
            Assert.Multiple(() =>
            {
                Assert.That(Step([], Storage(84)).States, Is.Empty);
                Assert.That(Step([], Storage(90)).Sends, Has.Count.EqualTo(1));
            });
        }

        void Step_WhenNodeOffline_ShouldMuteOtherEventsOfThatNode()
        {
            var step = Step([], Offline(), Storage(95, "pve1"));

            Assert.Multiple(() =>
            {
                Assert.That(step.Sends, Is.Empty);
                Assert.That(step.States, Has.Count.EqualTo(2));
            });
        }

        void FrozenKeys_WhenOnlyTheUpdatesOfADatacenterAreUnread_ShouldFreezeOnlyThoseEvents()
        {
            string[] keys = ["updates-pending|Paris|pve1", "updates-pending|Lyon|pve9", "docker-stopped|Paris|101/web", "node-offline|Paris|pve1"];
            var unreadSources = new HashSet<string>(StringComparer.Ordinal) { NotificationEngineRules.SourcePrefix(NotificationCatalog.UpdatesPending, "Paris") };

            var frozen = NotificationEngineRules.FrozenKeys(keys, new HashSet<string>(StringComparer.Ordinal), unreadSources);

            Assert.That(frozen, Is.EquivalentTo(new[] { "updates-pending|Paris|pve1" }));
        }

        void FrozenKeys_WhenANodeIsOffline_ShouldFreezeItsLocalStoragesAndUpdatesButNotOtherNodes()
        {
            string[] keys = ["storage-full|dc|pve2/local", "storage-full|dc|pve20/local", "storage-full|dc|nas", "updates-pending|dc|pve2", "updates-pending|dc|pve20"];
            var frozen = NotificationEngineRules.FrozenKeys(keys, new HashSet<string>(StringComparer.Ordinal),
                NotificationEngineRules.OfflineNodeSources("dc", "pve2").ToHashSet(StringComparer.Ordinal));
            Assert.That(frozen, Is.EquivalentTo(new[] { "storage-full|dc|pve2/local", "updates-pending|dc|pve2" }));
        }

        void FrozenKeys_WhenADockerHostThrowsWhileRead_ShouldFreezeItsUnreadableEventToo()
        {
            string[] keys = ["docker-host-unreadable|dc|123", "docker-host-unreadable|dc|1234", "docker-stopped|dc|123/web", "docker-stopped|dc|124/web"];
            var frozen = NotificationEngineRules.FrozenKeys(keys, new HashSet<string>(StringComparer.Ordinal),
                NotificationEngineRules.UnreadDockerHostSources("dc", 123).ToHashSet(StringComparer.Ordinal));
            Assert.That(frozen, Is.EquivalentTo(new[] { "docker-host-unreadable|dc|123", "docker-stopped|dc|123/web" }));
        }

        void FrozenKeys_WhenOneDockerHostIsUnread_ShouldFreezeThatHostOnly()
        {
            string[] keys = ["docker-stopped|Paris|101/web", "docker-stopped|Paris|1010/db", "docker-stopped|Paris|102/web"];
            var unreadSources = new HashSet<string>(StringComparer.Ordinal) { NotificationEngineRules.SourcePrefix(NotificationCatalog.DockerStopped, "Paris", "101/") };

            var frozen = NotificationEngineRules.FrozenKeys(keys, new HashSet<string>(StringComparer.Ordinal), unreadSources);

            Assert.That(frozen, Is.EquivalentTo(new[] { "docker-stopped|Paris|101/web" }));
        }

        void Step_WhenNodeInMaintenance_ShouldMuteItsEvents()
        {
            var maintenance = new HashSet<string>(StringComparer.Ordinal) { NotificationEngineRules.NodeKey("Paris", "pve1") };

            var step = NotificationEngineRules.Step([], [Storage(95, "pve1")], Rules(), _Defaults, _Configured, maintenance, _Now);

            Assert.That(step.Sends, Is.Empty);
        }

        void Immediate_WhenRuleUnticked_ShouldSendNowhere()
        {
            var rules = Rules().Select(r => r with { Immediate = false }).ToList();
            var occurrence = new NotificationOccurrence(NotificationCatalog.ApiToken, "", "jeton", null, "Jeton créé", null);

            Assert.That(NotificationEngineRules.Immediate(occurrence, rules, _Defaults, _Configured), Is.Empty);
        }

        void FrozenKeys_WhenOneClientIsInItsWindow_ShouldNotFreezeAnotherClientWhoseCodeStartsTheSame()
        {
            var unreadSources = new HashSet<string>(StringComparer.Ordinal) { NotificationEngineRules.SourcePrefix(NotificationCatalog.ClientCheckFailed, "", "AB") };
            var frozen = NotificationEngineRules.FrozenKeys(["client-check-failed||AB", "client-check-failed||ABC"], new HashSet<string>(StringComparer.Ordinal), unreadSources);
            Assert.That(frozen, Is.EquivalentTo(new[] { "client-check-failed||AB" }));
        }

        void FrozenKeys_WhenADatacenterIsUnread_ShouldFreezeAllItsEvents()
        {
            var frozen = NotificationEngineRules.FrozenKeys(["node-offline|Paris|pve1", "node-offline|Lyon|pve2"], new HashSet<string>(StringComparer.Ordinal) { "Paris" },
                new HashSet<string>(StringComparer.Ordinal));

            Assert.That(frozen, Is.EquivalentTo(new[] { "node-offline|Paris|pve1" }));
        }

        void SilenceEnd_WhenChosen_ShouldEndAtTheExpectedHour(NotificationSilenceChoice choice, int hour, int endHour, int days)
        {
            var now = new DateTimeOffset(2026, 11, 1, hour, 0, 0, TimeSpan.FromHours(1));

            var end = NotificationEngineRules.SilenceEnd(choice, now, 24);

            Assert.That(end, Is.EqualTo(new DateTimeOffset(2026, 11, 1 + days, endHour, 0, 0, TimeSpan.FromHours(1))));
        }

        void StorageFullText_WhenNotShared_ShouldNameTheNode()
        {
            Assert.That(NotificationEngineRules.StorageFullText("local", 29, "pve2").ToString(), Does.Contain("pve2"));
            Assert.That(NotificationEngineRules.StorageFullText("ceph", 29, null).ToString(), Does.Not.Contain("pve"));

            // The sent message says which threshold was crossed, and the Teams card does not repeat the title.
            var sent = Step([], Storage(90)).Sends.Single().Occurrence.Title.ToString();
            Assert.That(sent, Does.StartWith("ceph").And.Contain("85"));
            Assert.That(Wilco.Api.Services.NotificationService.WithoutTitle("[Wilco] Stockage x", "Stockage x\n\nDatacenter : Paris"), Is.EqualTo("Datacenter : Paris"));
            Assert.That(Wilco.Api.Services.NotificationService.WithoutTitle("[Wilco] Sujet", "Corps seul"), Is.EqualTo("Corps seul"));
        }

        void Step_WhenEventEnded_ShouldDropItsState()
        {
            var state = new NotificationState(Offline().Key, NotificationCatalog.NodeOffline, _Now.AddMinutes(-5), _Now, _Now);

            Assert.That(Step([state]).States, Is.Empty);
        }

        void Step_WhenChosenSystemNotConfigured_ShouldNotSend()
        {
            var step = NotificationEngineRules.Step([], [Storage(95)], Rules(), _Defaults, [IntegrationType.Smtp], _NoMaintenance, _Now);

            Assert.That(step.Sends, Is.Empty);
        }

        void Immediate_WhenRuleTicked_ShouldReturnChosenConfiguredSystems()
        {
            var occurrence = new NotificationOccurrence(NotificationCatalog.BackupFailed, "Paris", "job-1", null, "Passage en échec", null);

            Assert.That(NotificationEngineRules.Immediate(occurrence, Rules(), _Defaults, _Configured), Is.EqualTo(new[] { IntegrationType.Teams }));
        }

        void Immediate_WhenCountBelowThreshold_ShouldWait(int count, bool sent)
        {
            var occurrence = new NotificationOccurrence(NotificationCatalog.LocalLoginBlocked, "", "admin", null, "Connexion refusée", null, count);

            Assert.That(NotificationEngineRules.Immediate(occurrence, Rules(), _Defaults, _Configured), sent ? Is.Not.Empty : Is.Empty);
        }

        void HiddenHealthChecks_WhenHealthUnticked_ShouldHideItsChecks()
        {
            var rules = NotificationCatalog.Effective([]).Select(r => r.EventId == NotificationCatalog.HostAbove ? r with { Health = false } : r).ToList();

            Assert.That(NotificationCatalog.HiddenHealthChecks(rules), Is.EquivalentTo(new[] { "node-cpu", "node-ram", "node-swap", "node-peak-cpu", "node-peak-ram" }));
        }

        void SilenceEnd_WhenLongerThanTheMaximum_ShouldStopAtTheMaximum()
        {
            var now = new DateTimeOffset(2026, 11, 1, 14, 0, 0, TimeSpan.FromHours(1));

            Assert.That(NotificationEngineRules.SilenceEnd(NotificationSilenceChoice.UntilEight, now, 4), Is.EqualTo(now.AddHours(4)));
        }

        void Silenced_WhenTheEndIsPast_ShouldKeepOnlyTheOngoingSilences()
        {
            var result = NotificationEngineRules.Silenced([("prod", _Now.AddHours(1)), ("labo", _Now.AddMinutes(-1))], _Now);

            Assert.That(result, Is.EquivalentTo(new[] { "prod" }));
        }

        void Immediate_WhenUnknownEvent_ShouldSendNowhere() =>
            Assert.That(NotificationEngineRules.Immediate(new NotificationOccurrence("inconnu", "", null, null, "x", null), Rules(), _Defaults, _Configured), Is.Empty);

        // The expiry reminder states the time left from the moment it is (re)built, not from the start of the round.
        void LaboExpiring_WhenBuiltAtAnotherTime_ShouldSayTheDaysLeftOfThatTime()
        {
            var early = NotificationEngineRules.LaboExpiring("Paris", "e1", "recette", "Ana", _Now.AddDays(1), _Now);
            var extended = NotificationEngineRules.LaboExpiring("Paris", "e1", "recette", "Ana", _Now.AddDays(3), _Now);

            Assert.That((early.Value, extended.Value), Is.EqualTo((1, 3)));
            Assert.That(extended.Title.ToString(), Does.Contain("3"));
        }

        void DaysLeft_WhenDeadlineInHours_ShouldRoundUp(int hours, int days) =>
            Assert.That(NotificationEngineRules.DaysLeft(_Now.AddHours(hours), _Now), Is.EqualTo(days));

        void Reached_WhenValueAgainstThreshold_ShouldCompareByKind(NotificationThresholdKind kind, int threshold, int value, bool reached) =>
            Assert.That(NotificationEngineRules.Reached(kind, threshold, value), Is.EqualTo(reached));
    }

    private static NotificationStep Step(IReadOnlyCollection<NotificationState> states, bool recovery, int reminderHours, params NotificationOccurrence[] occurrences) =>
        NotificationEngineRules.Step(states, occurrences, Rules(), _Defaults, _Configured, _NoMaintenance, _Now, null, recovery, reminderHours);
}
