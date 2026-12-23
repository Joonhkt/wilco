using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Coming up" card of a datacenter page: backups and maintenances scheduled for the next days.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class UpcomingRulesTests
{
    private static readonly TimeSpan _Offset = TimeSpan.FromHours(2);
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.CreateCustomTimeZone("test+2", _Offset, "test+2", "test+2");

    /// <summary>Samedi 17/10/2026, 20:08.</summary>
    private static readonly DateTimeOffset _Now = new(2026, 10, 17, 20, 8, 0, _Offset);

    private static BackupJobDto Job(string id, string schedule, DateTimeOffset? nextRun = null, bool enabled = true) => new()
    {
        Id = id, Schedule = schedule, NextRun = nextRun, Enabled = enabled, Storage = "pbs-demo", Selection = BackupSelection.VmIds, VmIds = [100, 101]
    };

    private static ScheduledMaintenanceDto Maintenance(int id, DateTimeOffset runAt, string datacenterId = "lab",
        ScheduledMaintenanceState state = ScheduledMaintenanceState.Pending) => new()
    {
        Id = id, DatacenterId = datacenterId, Node = "pve2", Title = "Maintenance de pve2 : évacuer, redémarrer", RunAt = runAt,
        RequestedBy = "amartin@example.com", State = state
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Events_ShouldListActiveBackupsAndPendingMaintenancesOfTheDatacenterNearestFirst", Events_ShouldListActiveBackupsAndPendingMaintenancesOfTheDatacenterNearestFirst),
            ("BackupText_ShouldSayWhatIsSavedAndWhere", BackupText_ShouldSayWhatIsSavedAndWhere),
            ("In_ShouldSayMinutesHoursOrDays", In_ShouldSayMinutesHoursOrDays),
            ("When_ShouldSayTonightTodayOrTheDay", When_ShouldSayTonightTodayOrTheDay),
            ("MaintenanceText_ShouldSeparateTheOperationsWithADot", MaintenanceText_ShouldSeparateTheOperationsWithADot),
            ("By_ShouldKeepTheNameBeforeTheAt", By_ShouldKeepTheNameBeforeTheAt),
            ("Events_WhenNextRunIsPast_ShouldComputeItFromTheSchedule", Events_WhenNextRunIsPast_ShouldComputeItFromTheSchedule),
            ("Events_WhenTheScheduleIsUnreadable_ShouldLeaveTheJobOut", Events_WhenTheScheduleIsUnreadable_ShouldLeaveTheJobOut));

        void Events_ShouldListActiveBackupsAndPendingMaintenancesOfTheDatacenterNearestFirst()
        {
            var jobs = new[]
            {
                Job("hebdo", "sun 02:00"),
                Job("sauvegarde-nuit", "21:00", _Now.AddMinutes(52)),
                Job("eteinte", "21:30", enabled: false),
                Job("mensuelle", "*-01 02:00")
            };
            var maintenances = new[]
            {
                Maintenance(1, _Now.AddHours(7)),
                Maintenance(2, _Now.AddHours(8), "prod"),
                Maintenance(3, _Now.AddHours(9), state: ScheduledMaintenanceState.Failed),
                Maintenance(4, _Now.AddDays(8))
            };

            var events = UpcomingRules.Events(jobs, maintenances, "lab", _Now, 7, _Zone);

            Assert.Multiple(() =>
            {
                Assert.That(events.Select(e => e.Kind), Is.EqualTo(new[] { UpcomingKind.Backup, UpcomingKind.Backup, UpcomingKind.Maintenance }),
                    "ni la désactivée, ni la mensuelle (hors des 7 jours), ni les maintenances d'un autre datacenter, refusées ou trop loin");
                Assert.That(events[0].At, Is.EqualTo(_Now.AddMinutes(52)), "prochain passage donné par Proxmox");
                Assert.That(events[0].Text, Does.StartWith("Sauvegarde « sauvegarde-nuit »"));
                Assert.That(events[1].At, Is.EqualTo(new DateTimeOffset(2026, 10, 18, 2, 0, 0, _Offset)), "calculé depuis l'horaire");
                Assert.That(events[2].By, Is.EqualTo("programmée par amartin"));
                Assert.That(events[2].Text, Is.EqualTo("Maintenance de pve2 · évacuer, redémarrer"));
            });
        }

        void BackupText_ShouldSayWhatIsSavedAndWhere()
        {
            var job = Job("sauvegarde-nuit", "21:00");

            Assert.Multiple(() =>
            {
                Assert.That(UpcomingRules.BackupText(job), Is.EqualTo("Sauvegarde « sauvegarde-nuit » · 2 VM · vers pbs-demo"));
                Assert.That(UpcomingRules.BackupText(job with { Selection = BackupSelection.All, VmIds = [] }),
                    Is.EqualTo("Sauvegarde « sauvegarde-nuit » · toutes les VM · vers pbs-demo"));
                Assert.That(UpcomingRules.BackupText(job with { Selection = BackupSelection.All, Excluded = [105] }),
                    Is.EqualTo("Sauvegarde « sauvegarde-nuit » · toutes les VM sauf 1 · vers pbs-demo"));
                Assert.That(UpcomingRules.BackupText(job with { Selection = BackupSelection.Pool, Pool = "prod", Storage = null }),
                    Is.EqualTo("Sauvegarde « sauvegarde-nuit » · pool « prod »"));
            });
        }

        void In_ShouldSayMinutesHoursOrDays()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpcomingRules.In(_Now.AddMinutes(52), _Now), Is.EqualTo("dans 52 min"));
                Assert.That(UpcomingRules.In(_Now.AddMinutes(200), _Now), Is.EqualTo("dans 3 h"));
                Assert.That(UpcomingRules.In(_Now.AddHours(50), _Now), Is.EqualTo("dans 2 j"));
                Assert.That(UpcomingRules.In(_Now.AddSeconds(-30), _Now), Is.EqualTo("dans 1 min"), "jamais « dans 0 min »");
            });
        }

        void When_ShouldSayTonightTodayOrTheDay()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpcomingRules.When(new DateTimeOffset(2026, 10, 17, 21, 0, 0, _Offset), _Now, _Zone), Is.EqualTo("Ce soir 21:00"));
                Assert.That(UpcomingRules.When(new DateTimeOffset(2026, 10, 17, 14, 0, 0, _Offset), _Now.AddHours(-8), _Zone), Is.EqualTo("Aujourd'hui 14:00"));
                Assert.That(UpcomingRules.When(new DateTimeOffset(2026, 10, 18, 3, 0, 0, _Offset), _Now, _Zone), Is.EqualTo("Dim. 18/10 03:00"));
                Assert.That(UpcomingRules.When(new DateTimeOffset(2027, 12, 31, 3, 0, 0, _Offset), _Now, _Zone), Is.EqualTo("Ven. 31/12/2027 03:00"), "autre année : dite");
            });
        }

        void MaintenanceText_ShouldSeparateTheOperationsWithADot()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpcomingRules.MaintenanceText("Maintenance de pve2 : évacuer, redémarrer"), Is.EqualTo("Maintenance de pve2 · évacuer, redémarrer"));
                Assert.That(UpcomingRules.MaintenanceText("Évacuer pve1"), Is.EqualTo("Évacuer pve1"));
            });
        }

        void By_ShouldKeepTheNameBeforeTheAt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UpcomingRules.By("amartin@example.com"), Is.EqualTo("programmée par amartin"));
                Assert.That(UpcomingRules.By(""), Is.Null);
            });
        }

        void Events_WhenNextRunIsPast_ShouldComputeItFromTheSchedule()
        {
            var events = UpcomingRules.Events([Job("nuit", "21:00", _Now.AddHours(-1))], [], "lab", _Now, 7, _Zone);

            Assert.That(events.Single().At, Is.EqualTo(new DateTimeOffset(2026, 10, 17, 21, 0, 0, _Offset)));
        }

        void Events_WhenTheScheduleIsUnreadable_ShouldLeaveTheJobOut() =>
            Assert.That(UpcomingRules.Events([Job("bizarre", "funday")], [], "lab", _Now, 7, _Zone), Is.Empty);
    }
}
