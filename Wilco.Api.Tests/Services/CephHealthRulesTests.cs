using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Ceph health rules of the Health page (pure core HealthService.CephFindings), thresholds of docs/sante.md.</summary>
[TestFixture]
public sealed class CephHealthRulesTests
{
    private const string Link = "/datacenters/dc/ceph";
    private static readonly DatacenterRef _Dc = new("dc", "Paris", DatacenterProtection.Production);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CephFindings_WhenOsdDownOrOut_ShouldBeCriticalWithOsdsAndReplaceCephOsdDownCheck", CephFindings_WhenOsdDownOrOut_ShouldBeCriticalWithOsdsAndReplaceCephOsdDownCheck),
            ("CephFindings_WhenOsdsAreSlowByLatency_ShouldGiveOneWarningWithTheSlowestFirst", CephFindings_WhenOsdsAreSlowByLatency_ShouldGiveOneWarningWithTheSlowestFirst),
            ("CephFindings_WhenWarnCheck_ShouldGiveOneWarningPerCheckInFrenchWithCephMessageAndDetails", CephFindings_WhenWarnCheck_ShouldGiveOneWarningPerCheckInFrenchWithCephMessageAndDetails),
            ("CephFindings_WhenTwoSitesAndAPoolRuleIgnoresThem_ShouldWarnForThatPool", CephFindings_WhenTwoSitesAndAPoolRuleIgnoresThem_ShouldWarnForThatPool),
            ("CephFindings_WhenNooutOnly_ShouldGiveInformationInsteadOfOsdmapFlagsWarning", CephFindings_WhenNooutOnly_ShouldGiveInformationInsteadOfOsdmapFlagsWarning),
            ("CephFindings_WhenNooutSetForTooLong_ShouldWarnWithItsOwnCheck", () =>
            {
                var now = new DateTimeOffset(2026, 11, 6, 8, 0, 0, TimeSpan.Zero);
                Assert.That(HealthService.NooutTooOld(now.AddHours(-13), now, 12), Is.True);
                Assert.That(HealthService.NooutTooOld(now.AddHours(-11), now, 12), Is.False);
                Assert.That(HealthService.NooutTooOld(null, now, 12), Is.False, "date inconnue");
                var finding = HealthService.CephFindings(Ceph(checks: [Check("OSDMAP_FLAGS", "noout flag(s) set")], flags: ["noout"]), Link, nooutOldHours: 12).Single();
                Assert.That((finding.Check, finding.Severity), Is.EqualTo((HealthCheckIds.CephNooutOld, HealthSeverity.Warning)));
                Assert.That(finding.Title, Does.Contain("12 h"));
            }),
            ("CephFindings_WhenNooutWasSetByAMaintenance_ShouldSayWhenAndByWhichNode", CephFindings_WhenNooutWasSetByAMaintenance_ShouldSayWhenAndByWhichNode),
            ("CephFindings_WhenOtherFlags_ShouldWarnAboutThem", CephFindings_WhenOtherFlags_ShouldWarnAboutThem),
            ("CephFindings_WhenManyDetailLines_ShouldKeepFiveAndCountTheRest", CephFindings_WhenManyDetailLines_ShouldKeepFiveAndCountTheRest),
            ("CephFindings_WhenDetailLinesAreSetInTheSettings_ShouldKeepThatMany", CephFindings_WhenDetailLinesAreSetInTheSettings_ShouldKeepThatMany),
            ("CephFindings_WhenStatusDegradedWithoutReadableCheck_ShouldReportTheStatus", CephFindings_WhenStatusDegradedWithoutReadableCheck_ShouldReportTheStatus),
            ("CephFindings_WhenNoOsdReachesTheLatencyThreshold_ShouldSayNothing", CephFindings_WhenNoOsdReachesTheLatencyThreshold_ShouldSayNothing),
            ("CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity (0.74, null)", () => CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(0.74, null)),
            ("CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity (0.75, HealthSeverity.Warning)", () => CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(0.75, HealthSeverity.Warning)),
            ("CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity (0.849, HealthSeverity.Warning)", () => CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(0.849, HealthSeverity.Warning)),
            ("CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity (0.85, HealthSeverity.Critical)", () => CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(0.85, HealthSeverity.Critical)),
            ("CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity (0.97, HealthSeverity.Critical)", () => CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(0.97, HealthSeverity.Critical)),
            ("CephFindings_WhenNotInstalledOrUnreadable_ShouldFindNothing", CephFindings_WhenNotInstalledOrUnreadable_ShouldFindNothing),
            ("CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem (0.64, null)", () => CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem(0.64, null)),
            ("CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem (0.65, HealthSeverity.Warning)", () => CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem(0.65, HealthSeverity.Warning)),
            ("CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem (0.80, HealthSeverity.Critical)", () => CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem(0.80, HealthSeverity.Critical)),
            ("CephFindings_WhenThresholdsAreSetInTheSettings_ShouldQuoteThemInTheDetail", CephFindings_WhenThresholdsAreSetInTheSettings_ShouldQuoteThemInTheDetail),
            ("CephFindings_WhenCephRaisedItsOwnSlowOpsAlert_ShouldNotAddAnotherPointForTheSameOsds", CephFindings_WhenCephRaisedItsOwnSlowOpsAlert_ShouldNotAddAnotherPointForTheSameOsds),
            ("CephFindings_WhenErrorCheck_ShouldBeCritical", CephFindings_WhenErrorCheck_ShouldBeCritical),
            ("CephFindings_WhenCheckIsMuted_ShouldIgnoreIt", CephFindings_WhenCheckIsMuted_ShouldIgnoreIt));

        void CephFindings_WhenOsdDownOrOut_ShouldBeCriticalWithOsdsAndReplaceCephOsdDownCheck()
        {
            var ceph = Ceph(
                checks: [Check("OSD_DOWN", "1 osds down"), Check("OSD_HOST_DOWN", "1 host (1 osds) down"), Check("PG_DEGRADED", "33 pgs degraded")],
                osds: new CephOsdCountsDto { Total = 9, Up = 8, In = 7 },
                hosts:
                [
                    new CephOsdHostDto
                    {
                        Name = "pve2",
                        Osds = [Osd(3, "up"), Osd(4, "down", @in: false), new CephOsdDto { Id = 5, Name = "osd.5", Host = "pve2", Status = "up", In = false }]
                    }
                ]);

            var findings = HealthService.CephFindings(ceph, Link);
            var osd = findings.Single(f => f.Severity == HealthSeverity.Critical);

            Assert.Multiple(() =>
            {
                Assert.That(osd.Title, Is.EqualTo("OSD Ceph hors service : arrêtés 1, sortis du cluster 2"));
                Assert.That(osd.Items.Select(i => i.Label), Is.EqualTo(new[] { "osd.4 (pve2)", "osd.5 (pve2)" }));
                Assert.That(osd.Items[0].Note, Is.EqualTo("arrêté (down), sorti du cluster (out)"));
                Assert.That(osd.Items.All(i => i.Link == Link), Is.True);
                Assert.That(findings.Select(f => f.Title), Has.None.Contains("OSD_DOWN").And.None.Contains("OSD_HOST_DOWN"), "pas de doublon");
                Assert.That(findings.Select(f => f.Check), Has.Some.EqualTo("ceph.pg_degraded"));
            });
        }

        void CephFindings_WhenOsdsAreSlowByLatency_ShouldGiveOneWarningWithTheSlowestFirst()
        {
            // The Ceph page showed slow OSDs, Health said nothing about them.
            var ceph = Ceph("HEALTH_OK", hosts:
            [
                new CephOsdHostDto
                {
                    Name = "pve2",
                    Osds = [Osd(3, "up") with { ApplyLatencyMs = 12 }, Osd(4, "up") with { CommitLatencyMs = 80 }, Osd(5, "up") with { ApplyLatencyMs = 90, CommitLatencyMs = 2 }]
                }
            ]);

            var finding = HealthService.CephFindings(ceph, Link, slowOsdMs: 50).Single();

            Assert.Multiple(() =>
            {
                Assert.That(finding, Is.Not.Null.And.Property(nameof(HealthFindingDto.Severity)).EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.CephSlowOsd));
                Assert.That(finding.Title, Does.StartWith("2 OSD lents").And.Contain("médiane").And.Contain("50 ms"), "dit quelle latence fait l'alerte");
                Assert.That(finding.Items.Select(i => i.Label), Is.EqualTo(new[] { "osd.5 (pve2)", "osd.4 (pve2)" }), "le plus lent d'abord");
            });
        }

        void CephFindings_WhenWarnCheck_ShouldGiveOneWarningPerCheckInFrenchWithCephMessageAndDetails()
        {
            var findings = HealthService.CephFindings(Ceph(checks:
            [
                Check("PG_DEGRADED", "Degraded data redundancy: 2 pgs degraded", details: ["pg 2.1 is active+undersized+degraded", "pg 2.7 is active+undersized+degraded"]),
                Check("POOL_TOO_FEW_PGS", "1 pools have too few placement groups")
            ]), Link);

            Assert.Multiple(() =>
            {
                Assert.That(findings, Has.Count.EqualTo(2));
                Assert.That(findings.All(f => f is { Severity: HealthSeverity.Warning, Category: "Ceph", Link: Link, DatacenterName: "Paris" }), Is.True);
                Assert.That(findings[0].Title, Is.EqualTo("Redondance réduite, reconstruction en cours"), "code connu : en français, sans le code");
                Assert.That(findings[0].Detail,
                    Is.EqualTo("Degraded data redundancy: 2 pgs degraded · pg 2.1 is active+undersized+degraded · pg 2.7 is active+undersized+degraded"),
                    "message de Ceph en tête du détail");
                Assert.That(findings[1].Title, Is.EqualTo("1 pool avec trop peu de PG"), "le nombre en tête, jamais coupé");
                Assert.That(findings[1].Detail, Is.EqualTo("1 pools have too few placement groups"));
            });
        }

        void CephFindings_WhenTwoSitesAndAPoolRuleIgnoresThem_ShouldWarnForThatPool()
        {
            var ceph = Ceph(health: "HEALTH_OK", hosts: [new() { Name = "pve1", Site = "paris" }, new() { Name = "pve2", Site = "lyon" }]) with
            {
                Pools =
                [
                    new() { Name = "ceph-vm", CrushRule = "replicated_rule", SpreadsSites = false },
                    new() { Name = "ceph-bulk", CrushRule = "wilco_sites_2", SpreadsSites = true }
                ]
            };

            var finding = HealthService.CephFindings(ceph, "/ceph").Single();

            Assert.Multiple(() =>
            {
                Assert.That((finding.Severity, finding.Check, finding.Subject), Is.EqualTo((HealthSeverity.Warning, "ceph-pool-sites", "ceph-vm")));
                Assert.That(finding.Title, Is.EqualTo("Pool ceph-vm : copies parfois toutes dans un même site"));
                Assert.That(finding.Detail, Does.StartWith("Ceph a 2 sites, mais la règle replicated_rule"));
                Assert.That(HealthService.CephFindings(ceph with { Hosts = [new() { Name = "pve1", Site = "paris" }] }, "/ceph"), Is.Empty, "un seul site");
            });
        }

        void CephFindings_WhenNooutWasSetByAMaintenance_ShouldSayWhenAndByWhichNode()
        {
            var at = new DateTimeOffset(2026, 10, 30, 21, 10, 0, TimeSpan.Zero);
            static AuditEntryDto Entry(long id, DateTimeOffset when, string value, bool success = true) => new()
            {
                Id = id, Timestamp = when, Action = AuditActions.CephFlag, Success = success, UserEmail = "autre@example.com",
                Details = $"noout = {value} (pve2)",
                DetailParts = AuditDetail.Of("AuditText_Maint_Noout", value, "pve2").ToJson()
            };

            var set = HealthService.NooutOriginOf([Entry(3, at.AddMinutes(5), "1", success: false), Entry(2, at, "1"), Entry(1, at.AddHours(-3), "0")]);
            var removed = HealthService.NooutOriginOf([Entry(2, at, "0"), Entry(1, at.AddHours(-3), "1")]);
            var finding = HealthService.CephFindings(Ceph(checks: [Check("OSDMAP_FLAGS", "noout flag(s) set")], flags: ["noout"]), Link, nooutOrigin: set).Single();

            Assert.Multiple(() =>
            {
                Assert.That(set, Is.EqualTo(new HealthService.NooutOrigin(at, "pve2")), "l'échec est écarté, la pose la plus récente gagne");
                Assert.That(removed, Is.Null, "dernière ligne = retrait : l'origine n'est pas dite");
                Assert.That(finding.Detail, Does.Contain("par la maintenance de pve2").And.Contain("2026").And.Not.Contain("autre@example.com"));
            });
        }

        void CephFindings_WhenNooutOnly_ShouldGiveInformationInsteadOfOsdmapFlagsWarning()
        {
            var findings = HealthService.CephFindings(Ceph(checks: [Check("OSDMAP_FLAGS", "noout flag(s) set")], flags: ["noout"]), Link);

            var noout = findings.Single();
            Assert.Multiple(() =>
            {
                Assert.That(noout.Severity, Is.EqualTo(HealthSeverity.Info));
                Assert.That(noout.Title, Is.EqualTo("Ceph attend avant de reconstruire un disque en panne"));
                Assert.That(noout.Detail, Does.Contain("à retirer ensuite").And.Contain("ceph osd unset noout"));
            });
        }

        void CephFindings_WhenOtherFlags_ShouldWarnAboutThem()
        {
            var findings = HealthService.CephFindings(Ceph(checks: [Check("OSDMAP_FLAGS", "noout,norebalance,norecover flag(s) set")],
                flags: ["noout", "norebalance", "norecover"]), Link);

            Assert.Multiple(() =>
            {
                Assert.That(findings.Select(f => f.Severity), Is.EquivalentTo(new[] { HealthSeverity.Info, HealthSeverity.Warning }));
                Assert.That(findings.Single(f => f.Severity == HealthSeverity.Warning).Title, Is.EqualTo("Flags Ceph posés : norebalance, norecover"));
                Assert.That(findings.Select(f => f.Title), Has.None.Contains("OSDMAP_FLAGS"));
            });
        }

        void CephFindings_WhenManyDetailLines_ShouldKeepFiveAndCountTheRest()
        {
            var details = Enumerable.Range(1, 8).Select(i => $"pg 2.{i} is stuck undersized").ToList();

            var detail = HealthService.CephFindings(Ceph(checks: [Check("PG_DEGRADED", "8 pgs degraded", details: details)]), Link).Single().Detail;

            Assert.Multiple(() =>
            {
                Assert.That(detail, Does.Contain("pg 2.5 is stuck undersized").And.Not.Contain("pg 2.6"));
                Assert.That(detail, Does.EndWith("… autres lignes sur la page Ceph : 3"));
            });
        }

        void CephFindings_WhenDetailLinesAreSetInTheSettings_ShouldKeepThatMany()
        {
            var details = Enumerable.Range(1, 8).Select(i => $"pg 2.{i} is stuck undersized").ToList();

            var detail = HealthService.CephFindings(Ceph(checks: [Check("PG_DEGRADED", "8 pgs degraded", details: details)]), Link, maxDetailLines: 2).Single().Detail;

            Assert.Multiple(() =>
            {
                Assert.That(detail, Does.Contain("pg 2.2 is stuck undersized").And.Not.Contain("pg 2.3"));
                Assert.That(detail, Does.EndWith("… autres lignes sur la page Ceph : 6"));
            });
        }

        void CephFindings_WhenStatusDegradedWithoutReadableCheck_ShouldReportTheStatus()
        {
            var finding = HealthService.CephFindings(Ceph("HEALTH_WARN"), Link).Single();

            Assert.Multiple(() =>
            {
                Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Title, Is.EqualTo("Ceph en HEALTH_WARN"));
            });
        }

        void CephFindings_WhenNoOsdReachesTheLatencyThreshold_ShouldSayNothing()
        {
            var ceph = Ceph("HEALTH_OK", hosts: [new CephOsdHostDto { Name = "pve2", Osds = [Osd(3, "up") with { ApplyLatencyMs = 13 }] }]);

            Assert.Multiple(() =>
            {
                Assert.That(HealthService.CephFindings(ceph, Link, slowOsdMs: 50), Is.Empty);
                Assert.That(HealthService.CephFindings(ceph, Link), Is.Empty, "sans seuil donné : rien");
            });
        }

        void CephFindings_ShouldWarnFrom75AndBeCriticalFrom85PercentOfRawCapacity(double used, HealthSeverity? expected)
        {
            var bytes = (long)Math.Round(used * 100_000);
            var capacity = new CephCapacityDto { Total = 100_000, Used = bytes, Available = 100_000 - bytes };

            var finding = HealthService.CephFindings(Ceph("HEALTH_OK", capacity: capacity), Link).SingleOrDefault();

            Assert.That(finding?.Severity, Is.EqualTo(expected));
            if (finding is not null)
                Assert.That(finding.Title, Does.StartWith("Ceph rempli à"));
        }

        void CephFindings_WhenNotInstalledOrUnreadable_ShouldFindNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthService.CephFindings(new CephOverviewDto { Datacenter = _Dc, Installed = false }, Link), Is.Empty);
                Assert.That(HealthService.CephFindings(new CephOverviewDto { Datacenter = _Dc, Installed = true, Error = "403" }, Link), Is.Empty);
            });
        }

        void CephFindings_WhenThresholdsAreSetInTheSettings_ShouldUseThem(double used, HealthSeverity? expected)
        {
            var bytes = (long)Math.Round(used * 100_000);
            var capacity = new CephCapacityDto { Total = 100_000, Used = bytes, Available = 100_000 - bytes };
            var thresholds = CephCapacityThresholds.From(setting => setting == HealthSettings.CephCapacityWarningPercent ? 65 : 80);

            var finding = HealthService.CephFindings(Ceph("HEALTH_OK", capacity: capacity), Link, thresholds).SingleOrDefault();

            Assert.That(finding?.Severity, Is.EqualTo(expected));
        }

        void CephFindings_WhenThresholdsAreSetInTheSettings_ShouldQuoteThemInTheDetail()
        {
            var capacity = new CephCapacityDto { Total = 100_000, Used = 70_000, Available = 30_000 };
            var thresholds = CephCapacityThresholds.From(setting => setting == HealthSettings.CephCapacityWarningPercent ? 65 : 80);

            var detail = HealthService.CephFindings(Ceph("HEALTH_OK", capacity: capacity), Link, thresholds).Single().Detail;

            Assert.That(detail, Does.Contain("Seuils : 65 % et 80 %"));
        }

        void CephFindings_WhenCephRaisedItsOwnSlowOpsAlert_ShouldNotAddAnotherPointForTheSameOsds()
        {
            var ceph = Ceph(checks: [Check("BLUESTORE_SLOW_OP_ALERT", "2 OSD(s) experiencing slow operations in BlueStore")],
                hosts: [new CephOsdHostDto { Name = "pve2", Osds = [Osd(3, "up") with { ApplyLatencyMs = 90 }] }]);

            var findings = HealthService.CephFindings(ceph, Link, slowOsdMs: 50);

            Assert.That(findings.Single().Check, Is.EqualTo(HealthCheckIds.CephCheck("BLUESTORE_SLOW_OP_ALERT")));
        }

        void CephFindings_WhenErrorCheck_ShouldBeCritical()
        {
            var finding = HealthService.CephFindings(Ceph("HEALTH_ERR", [Check("PG_DAMAGED", "Possible data damage: 1 pg inconsistent", "HEALTH_ERR")]), Link)
                .Single();

            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Critical));
        }

        void CephFindings_WhenCheckIsMuted_ShouldIgnoreIt()
        {
            var findings = HealthService.CephFindings(Ceph("HEALTH_OK", [Check("RECENT_CRASH", "1 daemons have recently crashed", muted: true)]), Link);

            Assert.That(findings, Is.Empty);
        }
    }

    private static CephOverviewDto Ceph(string health = "HEALTH_WARN", IReadOnlyList<CephCheckDto>? checks = null, IReadOnlyList<string>? flags = null,
        CephOsdCountsDto? osds = null, IReadOnlyList<CephOsdHostDto>? hosts = null, CephCapacityDto? capacity = null) => new()
    {
        Datacenter = _Dc,
        Installed = true,
        Health = health,
        Checks = checks ?? [],
        Flags = (flags ?? []).Select(f => new CephFlagDto { Name = f }).ToList(),
        Osds = osds ?? new CephOsdCountsDto { Total = 3, Up = 3, In = 3 },
        Hosts = hosts ?? [],
        Capacity = capacity
    };

    private static CephCheckDto Check(string code, string message, string severity = "HEALTH_WARN", IReadOnlyList<string>? details = null, bool muted = false) =>
        new() { Code = code, Message = message, Severity = severity, Details = details ?? [], Muted = muted };

    private static CephOsdDto Osd(int id, string status, bool @in = true) => new() { Id = id, Name = $"osd.{id}", Host = "pve2", Status = status, In = @in };
}
