using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientDiskAlertsTests
{
    private static ClientDisksDto Disks() => new()
    {
        Disks =
        [
            new ClientDiskDto { VmId = 101, VmName = "delta-web-01", Mount = "/data", TotalBytes = 100, UsedBytes = 96, Level = ClientCheckLevel.Critical },
            new ClientDiskDto { VmId = 100, VmName = "delta-web", Mount = "/", TotalBytes = 100, UsedBytes = 86, Level = ClientCheckLevel.Warning },
            new ClientDiskDto { VmId = 100, VmName = "delta-web", Mount = "/var", TotalBytes = 100, UsedBytes = 40, Level = ClientCheckLevel.Ok }
        ]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HasAlert_WhenAClientOnlyHasAFullDisk_ShouldCountItLikeTheOtherAlerts", HasAlert_WhenAClientOnlyHasAFullDisk_ShouldCountItLikeTheOtherAlerts),
            ("Build_WhenTheClientIsInItsMaintenanceWindow_ShouldKeepItsAlertsAsPlanned", Build_WhenTheClientIsInItsMaintenanceWindow_ShouldKeepItsAlertsAsPlanned),
            ("FullDisks_WhenSomeVolumesAreFull_ShouldKeepOrangeAndRedMostFullFirst", FullDisks_WhenSomeVolumesAreFull_ShouldKeepOrangeAndRedMostFullFirst),
            ("BannerLines_WhenTheClientIsInItsMaintenanceWindow_ShouldSayNothingToTheClient", BannerLines_WhenTheClientIsInItsMaintenanceWindow_ShouldSayNothingToTheClient),
            ("Problems_WhenAVolumeIsFull_ShouldNameItInTheBanner", Problems_WhenAVolumeIsFull_ShouldNameItInTheBanner),
            ("InWindow_WhenTheWindowIsAbsentOrUnreadable_ShouldBeNull", InWindow_WhenTheWindowIsAbsentOrUnreadable_ShouldBeNull));

        void HasAlert_WhenAClientOnlyHasAFullDisk_ShouldCountItLikeTheOtherAlerts()
        {
            var checks = new ClientCheckSummaryDto { FullDisks = ClientCheckRules.FullDisks(Disks()) };
            var client = new ClientSummaryDto
            {
                Code = "delta", Name = "Delta SA", DatacenterId = "dc1", Checks = checks, Alerts = [.. checks.FullDisks]
            };

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.HasAlert(client, 30), Is.True);
                var items = ClientAlertsBoard.Build([client], 30, 7, DateTimeOffset.UtcNow);
                Assert.That(items, Has.Count.EqualTo(2));
                Assert.That(items[0].Label, Is.EqualTo("Disque de delta-web-01 plein à 96 %").Or.EqualTo("Disque de delta-web plein à 86 %"));
                Assert.That(items.All(i => i.Tab == ClientAlertsBoard.ChecksTab && i.Category == ClientAlertCategory.Check), Is.True);
            });
        }

        void Build_WhenTheClientIsInItsMaintenanceWindow_ShouldKeepItsAlertsAsPlanned()
        {
            var disks = new ClientSummaryDto
            {
                Code = "delta", Name = "Delta SA", DatacenterId = "dc1", Checks = new ClientCheckSummaryDto { InWindow = true },
                Alerts = [.. ClientCheckRules.FullDisks(Disks())]
            };
            var other = disks with { Code = "acme", Name = "Acme", Checks = new ClientCheckSummaryDto { InWindow = false } };

            var items = ClientAlertsBoard.Build([disks, other], 30, 7, DateTimeOffset.UtcNow);

            Assert.Multiple(() =>
            {
                Assert.That(items.Where(i => i.Code == "delta").All(i => i.Planned), Is.True, "dans la fenêtre : grisées");
                Assert.That(items.Where(i => i.Code == "acme").Any(i => i.Planned), Is.False, "hors fenêtre : normales");
                Assert.That(items, Has.Count.EqualTo(4));
            });
        }

        void FullDisks_WhenSomeVolumesAreFull_ShouldKeepOrangeAndRedMostFullFirst()
        {
            var alerts = ClientCheckRules.FullDisks(Disks());

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Select(a => (a.Subject, a.Percent, a.Critical)), Is.EqualTo(new[] { ("delta-web-01", (int?)96, true), ("delta-web", 86, false) }));
                Assert.That(alerts.All(a => a.Kind == ClientAlertKind.DiskFull), Is.True);
            });
        }

        void BannerLines_WhenTheClientIsInItsMaintenanceWindow_ShouldSayNothingToTheClient()
        {
            var alerts = new[] { new ClientAlertDto { Kind = ClientAlertKind.VmStopped, Subject = "delta-web", VmId = 100 } };

            Assert.Multiple(() =>
            {
                Assert.That(ClientOperatorRules.BannerLines([], alerts, "delta").Single().Saying, Is.Not.Null);
                Assert.That(ClientOperatorRules.BannerLines([], alerts, "delta", planned: true).Single().Saying, Is.Null);
            });
        }

        void Problems_WhenAVolumeIsFull_ShouldNameItInTheBanner()
        {
            var problems = ClientOperatorRules.Problems(new ClientChecksDto { Code = "delta", Disks = Disks() });

            Assert.That(problems.Select(p => p.Label), Does.Contain("Disque de delta-web-01 plein à 96 %"));
        }

        void InWindow_WhenTheWindowIsAbsentOrUnreadable_ShouldBeNull()
        {
            var checks = new ClientChecksDto { Code = "delta", Maintenance = new ClientMaintenanceDto { Window = "pas une fenêtre" } };

            Assert.That(ClientCheckRules.InWindow(checks, new DateTime(2026, 11, 3, 21, 0, 0)), Is.Null);
        }
    }
}
