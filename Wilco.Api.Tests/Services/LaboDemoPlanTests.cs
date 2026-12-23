using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Demo lab: consistent estate, environments to rebuild, dates of the history.</summary>
[TestFixture]
public sealed class LaboDemoPlanTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 9, 10, 0, 0, TimeSpan.FromHours(2));

    private static LaboEnvironmentDto Env(LaboState state, string? jobId, params string[] vms) => new()
    {
        Id = "e1", Name = "compil", State = state, JobId = jobId, Vms = [.. vms.Select((s, i) => new LaboVmDto { VmId = 100 + i, Status = s })]
    };

    private static LaboDemoEnvironment Spec(int daysLeft, bool running = true, int ageDays = 10) =>
        new(null, "env", LaboDemoPlan.ModelCombo, ageDays, daysLeft, 0, running, []);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Environments_ShouldTellACoherentStory", Environments_ShouldTellACoherentStory),
            ("Dates_WhenExpiringInThreeDays_ShouldShowThreeDaysAndMarkTheReminderSent", Dates_WhenExpiringInThreeDays_ShouldShowThreeDaysAndMarkTheReminderSent),
            ("Healthy_WhenAVmVanishedOrTheCountDiffersOrItFailed_ShouldBeFalse", Healthy_WhenAVmVanishedOrTheCountDiffersOrItFailed_ShouldBeFalse),
            ("Dates_WhenExpiredThreeDaysAgo_ShouldMarkTheExpiryNoticeSent", Dates_WhenExpiredThreeDaysAgo_ShouldMarkTheExpiryNoticeSent),
            ("Vanished_WhenAVmRemainsOrAnOperationRuns_ShouldBeFalse", Vanished_WhenAVmRemainsOrAnOperationRuns_ShouldBeFalse),
            ("Vanished_WhenEveryVmIsAbsentAndNothingRuns_ShouldBeTrue", Vanished_WhenEveryVmIsAbsentAndNothingRuns_ShouldBeTrue),
            ("Dates_WhenStoppedAfterTheEveningShutdown_ShouldDateItFromThisEvening", Dates_WhenStoppedAfterTheEveningShutdown_ShouldDateItFromThisEvening),
            ("Reason_ShouldDateTheNeedFromTheExpiration", Reason_ShouldDateTheNeedFromTheExpiration),
            ("Dates_WhenStoppedBeforeTheEveningShutdown_ShouldDateItFromYesterdayEvening", Dates_WhenStoppedBeforeTheEveningShutdown_ShouldDateItFromYesterdayEvening),
            ("Healthy_WhenReadyWithEveryVmPresent_ShouldBeTrue", Healthy_WhenReadyWithEveryVmPresent_ShouldBeTrue),
            ("Dates_WhenFarFromExpiry_ShouldSendNoReminder", Dates_WhenFarFromExpiry_ShouldSendNoReminder),
            ("Dates_WhenRunning_ShouldNotLookShutDownToday", Dates_WhenRunning_ShouldNotLookShutDownToday));

        void Environments_ShouldTellACoherentStory()
        {
            var all = LaboDemoPlan.Environments;
            var pending = all.Where(e => e.Pending is not null).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(all.Select(e => e.Name).Select(LaboValidator.EnvironmentName), Is.All.Null, "noms valides");
                Assert.That(all.SelectMany(e => e.Snapshots).Select(LaboValidator.SnapshotName), Is.All.Null, "snapshots valides");
                Assert.That(all.Count(e => e.Owner is null), Is.EqualTo(2), "deux environnements pour la personne qui présente");
                Assert.That(all.Select(e => e.Owner).Distinct().Count(), Is.EqualTo(4), "quatre personnes");
                Assert.That(all.Count(e => e.DaysLeft < 0), Is.EqualTo(1), "un expiré");
                Assert.That(all.Count(e => !e.Running), Is.GreaterThanOrEqualTo(2), "des éteints");
                Assert.That(pending.Select(e => e.Owner).Distinct().Count(), Is.EqualTo(pending.Count).And.GreaterThanOrEqualTo(2),
                    "demandes en attente de personnes différentes");
                Assert.That(all.Where(e => e.Pending is not null || e.Decision is not null).Select(e => e.Extensions), Is.All.EqualTo(2),
                    "une demande aux administrateurs suit les deux prolongations en libre-service");
                Assert.That(all.Where(e => e.Pending is not null).Select(e => e.DaysLeft), Is.All.GreaterThan(0), "demande avant l'expiration");
                Assert.That(all.Select(e => (e.Owner, e.Name)).Distinct().Count(), Is.EqualTo(all.Count), "un nom par personne");
                Assert.That(LaboDemoPlan.History.Select(h => h.Environment), Is.All.Not.AnyOf(all.Select(e => e.Name).ToArray()), "historique : supprimés");
            });
        }

        void Dates_WhenExpiringInThreeDays_ShouldShowThreeDaysAndMarkTheReminderSent()
        {
            var dates = LaboDemoPlan.Dates(_Now, Spec(3), reminderDays: 3, shutdownHour: 20);

            Assert.Multiple(() =>
            {
                Assert.That(LaboRules.DaysLeft(_Now, dates.ExpiresAt), Is.EqualTo(3));
                Assert.That(dates.ReminderSentAt, Is.Not.Null.And.LessThanOrEqualTo(_Now), "rappel déjà parti, pas renvoyé au démarrage");
                Assert.That(dates.ExpiredNoticeAt, Is.Null);
                Assert.That(dates.CreatedAt, Is.LessThan(dates.CleanAt));
                Assert.That(dates.ExpiresAt.Offset, Is.EqualTo(TimeSpan.Zero), "UTC, comme la base l'exige");
            });
        }

        void Healthy_WhenAVmVanishedOrTheCountDiffersOrItFailed_ShouldBeFalse() =>
            Assert.Multiple(() =>
            {
                Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Ready, null, "running", LaboService.AbsentVm), 2), Is.False, "VM disparue");
                Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Ready, null, "running"), 2), Is.False, "VM manquante");
                Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Failed, null, "running", "running"), 2), Is.False, "en échec");
                Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Ready, "job", "running", "running"), 2), Is.False, "opération en cours");
                Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Expired, null, "stopped", "stopped"), 2), Is.True, "expiré mais complet");
            });

        void Dates_WhenExpiredThreeDaysAgo_ShouldMarkTheExpiryNoticeSent()
        {
            var dates = LaboDemoPlan.Dates(_Now, Spec(-3), reminderDays: 3, shutdownHour: 20);

            Assert.Multiple(() =>
            {
                Assert.That(dates.ExpiresAt, Is.LessThan(_Now.AddDays(-2)));
                Assert.That(dates.ExpiredNoticeAt, Is.Not.Null.And.GreaterThan(dates.ExpiresAt));
                Assert.That(dates.ReminderSentAt, Is.Not.Null.And.LessThan(dates.ExpiresAt));
            });
        }

        void Vanished_WhenAVmRemainsOrAnOperationRuns_ShouldBeFalse() =>
            Assert.Multiple(() =>
            {
                Assert.That(LaboDemoPlan.Vanished(Env(LaboState.Ready, null, LaboService.AbsentVm, "running")), Is.False, "une VM reste");
                Assert.That(LaboDemoPlan.Vanished(Env(LaboState.Creating, null)), Is.False, "création qui démarre");
                Assert.That(LaboDemoPlan.Vanished(Env(LaboState.Deleting, "job", LaboService.AbsentVm)), Is.False, "suppression en cours");
            });

        void Vanished_WhenEveryVmIsAbsentAndNothingRuns_ShouldBeTrue() =>
            Assert.Multiple(() =>
            {
                Assert.That(LaboDemoPlan.Vanished(Env(LaboState.Ready, null, LaboService.AbsentVm, LaboService.AbsentVm)), Is.True);
                Assert.That(LaboDemoPlan.Vanished(Env(LaboState.Failed, null)), Is.True, "création interrompue avant le premier clone");
            });

        void Dates_WhenStoppedAfterTheEveningShutdown_ShouldDateItFromThisEvening()
        {
            var evening = _Now.AddHours(11);

            var dates = LaboDemoPlan.Dates(evening, Spec(10, running: false), reminderDays: 3, shutdownHour: 20);

            Assert.That(dates.LastAutoShutdownAt, Is.EqualTo(new DateTimeOffset(2026, 10, 9, 20, 0, 0, TimeSpan.FromHours(2))));
        }

        void Reason_ShouldDateTheNeedFromTheExpiration()
        {
            var pending = new LaboDemoPending("Recette jusqu'au {0:dd/MM}.", 25, 3);

            var reason = LaboDemoPlan.Reason(pending, new DateTimeOffset(2026, 10, 11, 8, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);

            Assert.That(reason, Is.EqualTo("Recette jusqu'au 05/11."));
        }

        void Dates_WhenStoppedBeforeTheEveningShutdown_ShouldDateItFromYesterdayEvening()
        {
            var dates = LaboDemoPlan.Dates(_Now, Spec(10, running: false), reminderDays: 3, shutdownHour: 20);

            Assert.That(dates.LastAutoShutdownAt, Is.EqualTo(new DateTimeOffset(2026, 10, 8, 20, 0, 0, TimeSpan.FromHours(2))));
        }

        void Healthy_WhenReadyWithEveryVmPresent_ShouldBeTrue() =>
            Assert.That(LaboDemoPlan.Healthy(Env(LaboState.Ready, null, "running", "stopped"), 2), Is.True);

        void Dates_WhenFarFromExpiry_ShouldSendNoReminder() =>
            Assert.That(LaboDemoPlan.Dates(_Now, Spec(12), reminderDays: 3, shutdownHour: 20).ReminderSentAt, Is.Null);

        void Dates_WhenRunning_ShouldNotLookShutDownToday() =>
            Assert.That(LaboDemoPlan.Dates(_Now, Spec(10), reminderDays: 3, shutdownHour: 20).LastAutoShutdownAt, Is.EqualTo(_Now));
    }
}
