using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tile colors: bar fill and border, usages and measurements where full = good (Ceph card, Ceph page).</summary>
[TestFixture]
public sealed class TileLevelsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""FillAndCard_WhenSeverity_ShouldUseItsColor (null, "usage-ok", null)""", () => FillAndCard_WhenSeverity_ShouldUseItsColor(null, "usage-ok", null)),
            ("""FillAndCard_WhenSeverity_ShouldUseItsColor (HealthSeverity.Info, "usage-ok", null)""", () => FillAndCard_WhenSeverity_ShouldUseItsColor(HealthSeverity.Info, "usage-ok", null)),
            ("""FillAndCard_WhenSeverity_ShouldUseItsColor (HealthSeverity.Warning, "usage-warning", "px-stat-warn")""", () => FillAndCard_WhenSeverity_ShouldUseItsColor(HealthSeverity.Warning, "usage-warning", "px-stat-warn")),
            ("""FillAndCard_WhenSeverity_ShouldUseItsColor (HealthSeverity.Critical, "usage-critical", "px-stat-alert")""", () => FillAndCard_WhenSeverity_ShouldUseItsColor(HealthSeverity.Critical, "usage-critical", "px-stat-alert")),
            ("Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity (512, 512, null)", () => Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity(512, 512, null)),
            ("Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity (0, 0, null)", () => Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity(0, 0, null)),
            ("Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity (500, 512, HealthSeverity.Warning)", () => Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity(500, 512, HealthSeverity.Warning)),
            ("Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity (0, 3, HealthSeverity.Warning)", () => Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity(0, 3, HealthSeverity.Warning)),
            ("Shortfall_WhenFull_ShouldBeGreenWhateverTheSeverity", Shortfall_WhenFull_ShouldBeGreenWhateverTheSeverity),
            ("Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical (6, 6, 6, null)", () => Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical(6, 6, 6, null)),
            ("Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical (6, 5, 6, HealthSeverity.Critical)", () => Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical(6, 5, 6, HealthSeverity.Critical)),
            ("Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical (6, 6, 5, HealthSeverity.Critical)", () => Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical(6, 6, 5, HealthSeverity.Critical)),
            ("Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical (0, 0, 0, null)", () => Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical(0, 0, 0, null)),
            ("""CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth (0, "HEALTH_ERR", null)""", () => CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth(0, "HEALTH_ERR", null)),
            ("""CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth (2, "HEALTH_WARN", HealthSeverity.Warning)""", () => CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth(2, "HEALTH_WARN", HealthSeverity.Warning)),
            ("CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth (1, null, HealthSeverity.Warning)", () => CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth(1, null, HealthSeverity.Warning)),
            ("""CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth (3, "HEALTH_ERR", HealthSeverity.Critical)""", () => CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth(3, "HEALTH_ERR", HealthSeverity.Critical)));

        void FillAndCard_WhenSeverity_ShouldUseItsColor(HealthSeverity? severity, string fill, string? card)
        {
            Assert.Multiple(() =>
            {
                Assert.That(TileLevels.Fill(severity), Is.EqualTo(fill));
                Assert.That(TileLevels.Card(severity), Is.EqualTo(card));
            });
        }

        void Shortfall_WhenSomeAreMissing_ShouldTakeTheGivenSeverity(long ok, long total, HealthSeverity? expected) =>
            Assert.That(TileLevels.Shortfall(ok, total, HealthSeverity.Warning), Is.EqualTo(expected));

        void Shortfall_WhenFull_ShouldBeGreenWhateverTheSeverity() =>
            Assert.That(TileLevels.Fill(TileLevels.Shortfall(3, 3, HealthSeverity.Critical)), Is.EqualTo("usage-ok"));

        void Osds_WhenAnOsdIsDownOrOut_ShouldBeCritical(int total, int up, int @in, HealthSeverity? expected) =>
            Assert.That(TileLevels.Osds(new CephOsdCountsDto { Total = total, Up = up, In = @in }), Is.EqualTo(expected));

        void CephAlerts_WhenActiveAlerts_ShouldFollowTheHealth(int alerts, string? health, HealthSeverity? expected) =>
            Assert.That(TileLevels.CephAlerts(alerts, health), Is.EqualTo(expected));
    }
}
