using Entities.Models;
using Wilco.Api.Connectors;

namespace Wilco.Api.Tests.Connectors;

/// <summary>Reading of Uptime Kuma public status pages (examples in the 1.23 format): probes, heartbeats, availability.</summary>
[TestFixture]
public sealed class UptimeKumaJsonTests
{
    private const string StatusPage = """
        {
          "config": {"slug":"clients","title":"Clients","description":null,"icon":"/icon.svg","theme":"auto","published":true,"showTags":false,
                     "domainNameList":[],"customCSS":"","footerText":null,"showPoweredBy":true,"googleAnalyticsId":null},
          "incident": null,
          "publicGroupList": [
            {"id":1,"name":"ACME Industrie","weight":1,"monitorList":[{"id":1,"name":"acme · app","sendUrl":0,"type":"http"},
                                                                       {"id":2,"name":"acme · MariaDB","sendUrl":0,"type":"port"}]},
            {"id":2,"name":"","weight":2,"monitorList":[{"id":5,"name":"citadel · app","sendUrl":0,"type":"http"}]},
            {"id":3,"name":"Vide","weight":3,"monitorList":[]}
          ],
          "maintenanceList": []
        }
        """;

    private const string Heartbeats = """
        {
          "heartbeatList": {
            "1": [{"status":0,"time":"2026-10-03 08:10:00.000","msg":"timeout","ping":null},
                  {"status":1,"time":"2026-10-03 08:12:00.512","msg":"200 - OK","ping":42.6}],
            "2": [{"status":3,"time":"2026-10-03 08:12:00","msg":"","ping":null},
                  {"status":1,"time":"2026-10-03 08:00:00","msg":"","ping":2}],
            "5": []
          },
          "uptimeList": {"1_24": 0.9993, "2_24": 1, "5_720": 0.5, "x_24": 0.1}
        }
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Combine_ShouldTakeTheMostRecentBeatAndThe24HourUptime", Combine_ShouldTakeTheMostRecentBeatAndThe24HourUptime),
            ("ReadStatusPage_ShouldListMonitorsWithTheirGroup", ReadStatusPage_ShouldListMonitorsWithTheirGroup),
            ("ReadStatusPage_WhenNotAStatusPage_ShouldThrow", ReadStatusPage_WhenNotAStatusPage_ShouldThrow),
            ("Status_ShouldMapKumaCodes (0, UptimeStatus.Down)", () => Status_ShouldMapKumaCodes(0, UptimeStatus.Down)),
            ("Status_ShouldMapKumaCodes (1, UptimeStatus.Up)", () => Status_ShouldMapKumaCodes(1, UptimeStatus.Up)),
            ("Status_ShouldMapKumaCodes (2, UptimeStatus.Pending)", () => Status_ShouldMapKumaCodes(2, UptimeStatus.Pending)),
            ("Status_ShouldMapKumaCodes (3, UptimeStatus.Maintenance)", () => Status_ShouldMapKumaCodes(3, UptimeStatus.Maintenance)),
            ("Status_ShouldMapKumaCodes (9, UptimeStatus.Unknown)", () => Status_ShouldMapKumaCodes(9, UptimeStatus.Unknown)),
            ("""Time_ShouldReadKumaDatabaseTimesAsUtc ("2026-10-03 08:12:00.512", 2026, 10, 3, 8, 12, 0, 512)""", () => Time_ShouldReadKumaDatabaseTimesAsUtc("2026-10-03 08:12:00.512", 2026, 10, 3, 8, 12, 0, 512)),
            ("""Time_ShouldReadKumaDatabaseTimesAsUtc ("2026-10-03 08:12:00", 2026, 10, 3, 8, 12, 0, 0)""", () => Time_ShouldReadKumaDatabaseTimesAsUtc("2026-10-03 08:12:00", 2026, 10, 3, 8, 12, 0, 0)),
            ("""Time_ShouldReadKumaDatabaseTimesAsUtc ("2026-10-03T10:12:00+02:00", 2026, 10, 3, 8, 12, 0, 0)""", () => Time_ShouldReadKumaDatabaseTimesAsUtc("2026-10-03T10:12:00+02:00", 2026, 10, 3, 8, 12, 0, 0)),
            ("ReadFailure_ShouldRecognizeKumaRefusals (\"\"\"{\"ok\":false,\"msg\":\"Status Page Not Found\"}\"\"\", \"Status Page Not Found\")", () => ReadFailure_ShouldRecognizeKumaRefusals("""{"ok":false,"msg":"Status Page Not Found"}""", "Status Page Not Found")),
            ("ReadFailure_ShouldRecognizeKumaRefusals (\"\"\"{\"status\":\"fail\",\"msg\":\"Status Page Not Found\"}\"\"\", \"Status Page Not Found\")", () => ReadFailure_ShouldRecognizeKumaRefusals("""{"status":"fail","msg":"Status Page Not Found"}""", "Status Page Not Found")),
            ("ReadFailure_ShouldRecognizeKumaRefusals (\"\"\"{\"config\":{}}\"\"\", null)", () => ReadFailure_ShouldRecognizeKumaRefusals("""{"config":{}}""", null)),
            ("""ReadFailure_ShouldRecognizeKumaRefusals ("not json", null)""", () => ReadFailure_ShouldRecognizeKumaRefusals("not json", null)));

        void Combine_ShouldTakeTheMostRecentBeatAndThe24HourUptime()
        {
            var (beats, uptime) = UptimeKumaJson.ReadHeartbeats(Heartbeats);
            var monitors = UptimeKumaJson.Combine(UptimeKumaJson.ReadStatusPage(StatusPage), beats, uptime);
            var appRelease = monitors.Single(m => m.Id == 1);
            var mariaDb = monitors.Single(m => m.Id == 2);
            var citadel = monitors.Single(m => m.Id == 5);

            Assert.Multiple(() =>
            {
                Assert.That(appRelease is { Status: UptimeStatus.Up, PingMs: 43, Message: "200 - OK", Uptime24h: 0.9993, GroupName: "ACME Industrie" }, Is.True);
                Assert.That(appRelease.LastCheck, Is.EqualTo(new DateTimeOffset(2026, 10, 3, 8, 12, 0, 512, TimeSpan.Zero)), "heure UTC de la base");
                Assert.That(mariaDb is { Status: UptimeStatus.Maintenance, PingMs: null, Message: null, Uptime24h: 1.0 }, Is.True,
                    "le plus récent, quel que soit l'ordre de la liste");
                Assert.That(citadel is { Status: UptimeStatus.Unknown, LastCheck: null, Uptime24h: null }, Is.True, "sans battement ni disponibilité sur 24 h");
                Assert.That(uptime.Keys, Is.EquivalentTo(new[] { 1, 2 }), "seules les clés {id}_24");
            });
        }

        void ReadStatusPage_ShouldListMonitorsWithTheirGroup()
        {
            var monitors = UptimeKumaJson.ReadStatusPage(StatusPage);

            Assert.That(monitors, Is.EqualTo(new[]
            {
                new KumaMonitor(1, "acme · app", "ACME Industrie"), new KumaMonitor(2, "acme · MariaDB", "ACME Industrie"),
                new KumaMonitor(5, "citadel · app", null)
            }));
        }

        void ReadStatusPage_WhenNotAStatusPage_ShouldThrow() =>
            Assert.That(() => UptimeKumaJson.ReadStatusPage("{\"ok\":false,\"msg\":\"Status Page Not Found\"}"), Throws.InstanceOf<InvalidOperationException>());

        void Status_ShouldMapKumaCodes(int code, UptimeStatus expected) =>
            Assert.That(UptimeKumaJson.Status(code), Is.EqualTo(expected));

        void Time_ShouldReadKumaDatabaseTimesAsUtc(string value, int year, int month, int day, int hour, int minute, int second, int millisecond) =>
            Assert.That(UptimeKumaJson.Time(value), Is.EqualTo(new DateTimeOffset(year, month, day, hour, minute, second, millisecond, TimeSpan.Zero)));

        void ReadFailure_ShouldRecognizeKumaRefusals(string body, string? expected) =>
            Assert.That(UptimeKumaJson.ReadFailure(body), Is.EqualTo(expected));
    }
}
