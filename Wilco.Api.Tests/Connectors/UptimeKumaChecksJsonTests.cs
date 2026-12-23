using Entities.Models;
using Wilco.Api.Connectors;

namespace Wilco.Api.Tests.Connectors;

/// <summary>
///     Uptime Kuma for client management: tags and certificate expiry published by the status page, last outage among
///     the heartbeats, availability over 30 days read from the badge.
/// </summary>
[TestFixture]
public sealed class UptimeKumaChecksJsonTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReadHeartbeats_ShouldGiveTheLastDownBeatAmongPublishedOnes", ReadHeartbeats_ShouldGiveTheLastDownBeatAmongPublishedOnes),
            ("ReadStatusPage_WhenTagsAndCertificateExpiryArePublished_ShouldReadThem", ReadStatusPage_WhenTagsAndCertificateExpiryArePublished_ShouldReadThem),
            ("ReadHeartbeats_WhenTheMonitorIsDown_ShouldGiveTheStartOfTheCurrentOutage", ReadHeartbeats_WhenTheMonitorIsDown_ShouldGiveTheStartOfTheCurrentOutage),
            ("ReadBadgePercent_ShouldReadTheAccessibleLabelOfTheBadge", ReadBadgePercent_ShouldReadTheAccessibleLabelOfTheBadge));

        void ReadHeartbeats_ShouldGiveTheLastDownBeatAmongPublishedOnes()
        {
            const string json = """
                {"heartbeatList":{"1":[
                   {"status":1,"time":"2026-10-06 08:00:00.000","msg":"200 - OK","ping":40},
                   {"status":0,"time":"2026-10-06 08:01:00.000","msg":"timeout","ping":null},
                   {"status":0,"time":"2026-10-06 08:02:00.000","msg":"timeout","ping":null},
                   {"status":1,"time":"2026-10-06 08:03:00.000","msg":"200 - OK","ping":41}],
                 "2":[{"status":1,"time":"2026-10-06 08:03:00.000","msg":"","ping":2}]},
                 "uptimeList":{"1_24":0.99,"2_24":1}}
                """;

            var (beats, _) = UptimeKumaJson.ReadHeartbeats(json);
            var combined = UptimeKumaJson.Combine([new KumaMonitor(1, "web", null), new KumaMonitor(2, "db", null)], beats, new Dictionary<int, double>());

            Assert.Multiple(() =>
            {
                Assert.That(combined[0].Status, Is.EqualTo(UptimeStatus.Up), "dernier battement");
                Assert.That(combined[0].LastDownAt, Is.EqualTo(new DateTimeOffset(2026, 10, 6, 8, 2, 0, TimeSpan.Zero)));
                Assert.That(combined[1].LastDownAt, Is.Null, "aucune panne publiée");
            });
        }

        void ReadStatusPage_WhenTagsAndCertificateExpiryArePublished_ShouldReadThem()
        {
            const string json = """
                {"config":{"slug":"clients","showTags":true,"showCertificateExpiry":true},
                 "publicGroupList":[{"id":1,"name":"ACME Industrie","monitorList":[
                   {"id":1,"name":"acme · app","sendUrl":1,"type":"http","url":"https://app.acme.example",
                    "tags":[{"id":1,"monitor_id":1,"tag_id":1,"value":"acme","name":"client","color":"#059669"}],
                    "certExpiryDaysRemaining":23,"validCert":true},
                   {"id":2,"name":"acme · MariaDB","sendUrl":0,"type":"port","tags":[]}]}]}
                """;

            var monitors = UptimeKumaJson.ReadStatusPage(json);

            Assert.Multiple(() =>
            {
                Assert.That(monitors[0].Tags, Is.EqualTo(new[] { new UptimeTagDto("client", "acme") }));
                Assert.That((monitors[0].CertExpiryDays, monitors[0].CertValid, monitors[0].Url), Is.EqualTo(((int?)23, (bool?)true, "https://app.acme.example")));
                Assert.That((monitors[1].CertExpiryDays, monitors[1].CertValid, monitors[1].Url), Is.EqualTo(((int?)null, (bool?)null, (string?)null)));
            });
        }

        void ReadHeartbeats_WhenTheMonitorIsDown_ShouldGiveTheStartOfTheCurrentOutage()
        {
            const string json = """
                {"heartbeatList":{"1":[
                   {"status":0,"time":"2026-10-22 23:30:00.000","msg":"timeout","ping":null},
                   {"status":1,"time":"2026-10-22 23:40:00.000","msg":"200 - OK","ping":40},
                   {"status":0,"time":"2026-10-22 23:46:00.000","msg":"timeout","ping":null},
                   {"status":0,"time":"2026-10-22 23:47:00.000","msg":"timeout","ping":null}],
                 "2":[{"status":1,"time":"2026-10-22 23:47:00.000","msg":"","ping":2}]}}
                """;

            var (beats, _) = UptimeKumaJson.ReadHeartbeats(json);

            Assert.Multiple(() =>
            {
                Assert.That(beats[1].DownSince, Is.EqualTo(new DateTimeOffset(2026, 10, 22, 23, 46, 0, TimeSpan.Zero)), "début de la panne en cours, pas la précédente");
                Assert.That(beats[2].DownSince, Is.Null, "sonde en ligne");
            });
        }

        void ReadBadgePercent_ShouldReadTheAccessibleLabelOfTheBadge()
        {
            const string badge = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"132\" height=\"20\" role=\"img\" aria-label=\"Uptime (30d): 99.98%\">" +
                                 "<title>Uptime (30d): 99.98%</title><g><text>Uptime (30d)</text><text>99.98%</text></g></svg>";

            Assert.Multiple(() =>
            {
                Assert.That(UptimeKumaJson.ReadBadgePercent(badge), Is.EqualTo(0.9998).Within(1e-9));
                Assert.That(UptimeKumaJson.ReadBadgePercent("<svg><title>Uptime (30d): 100%</title></svg>"), Is.EqualTo(1));
                Assert.That(UptimeKumaJson.ReadBadgePercent("<svg aria-label=\"Uptime (30d): N/A\"></svg>"), Is.Null);
                Assert.That(UptimeKumaJson.ReadBadgePercent(""), Is.Null);
            });
        }
    }
}
