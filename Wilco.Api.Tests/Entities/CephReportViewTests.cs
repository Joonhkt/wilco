using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph and PG report (CephReportView): pg_num written by "Apply", pools to adjust, cluster to handle.</summary>
[TestFixture]
public sealed class CephReportViewTests
{
    private static CephPoolDto Pool(CephPgAdvice advice, int pg, int recommended, string? autoscale = "warn", long backfill = 0, params int[] steps) => new()
    {
        Name = "ceph-vm", Advice = advice, PgNum = pg, RecommendedPg = recommended, Autoscale = autoscale, BackfillBytes = backfill, PgSteps = steps
    };

    private static CephReportDto Report(params CephPoolDto[] pools) => new()
    {
        Datacenter = new DatacenterRef("paris", "Paris", DatacenterProtection.Production), Available = true, Health = "HEALTH_OK", Pools = pools,
        Capacity = new CephCapacityDto { Total = 100, Used = 40 }
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ApplyRefusals_WhenCephIsUnreadableOrNotHealthy_ShouldRefuseWithTheReason", ApplyRefusals_WhenCephIsUnreadableOrNotHealthy_ShouldRefuseWithTheReason),
            ("CheckLabel_WhenCephCheckGiven_ShouldBeShortFrench", CheckLabel_WhenCephCheckGiven_ShouldBeShortFrench),
            ("ToTreat_ShouldFlagHealthOsdsSpaceAndPools", ToTreat_ShouldFlagHealthOsdsSpaceAndPools),
            ("CheckLabel_WhenTheCodeIsKnownByThePageWords_ShouldGiveItsShortLabelWithTheCount", CheckLabel_WhenTheCodeIsKnownByThePageWords_ShouldGiveItsShortLabelWithTheCount),
            ("PgTarget_WhenFineOrLeftToTheAutoscalerOrUnknown_ShouldBeNull", PgTarget_WhenFineOrLeftToTheAutoscalerOrUnknown_ShouldBeNull),
            ("PgTarget_WhenAStrongIncreaseMovesData_ShouldProposeTheFirstStepOnly", PgTarget_WhenAStrongIncreaseMovesData_ShouldProposeTheFirstStepOnly),
            ("PgTarget_ShouldProposeTheRecommendation", PgTarget_ShouldProposeTheRecommendation));

        void ApplyRefusals_WhenCephIsUnreadableOrNotHealthy_ShouldRefuseWithTheReason()
        {
            var dc = new DatacenterRef("dc", "Paris", DatacenterProtection.Test);
            var healthy = new CephOverviewDto
            {
                Datacenter = dc, Installed = true, Health = "HEALTH_WARN", Flags = [new CephFlagDto { Name = "noout" }],
                Pgs = new CephPgSummaryDto { States = [new CephPgStateDto { State = "active+clean", Count = 128 }] }
            };
            Assert.Multiple(() =>
            {
                Assert.That(CephReportView.ApplyRefusals(healthy), Is.Empty, "trop peu de PG (HEALTH_WARN) et noout : c'est le but");
                Assert.That(CephReportView.ApplyRefusals(new CephOverviewDto { Datacenter = dc, Error = "Proxmox injoignable" }), Is.EqualTo(new[] { "Proxmox injoignable" }));
                Assert.That(CephReportView.ApplyRefusals(new CephOverviewDto { Datacenter = dc }), Is.Empty, "sans Ceph : pool introuvable");
                Assert.That(CephReportView.ApplyRefusals(healthy with { Health = "HEALTH_ERR" }), Is.Not.Empty);
                Assert.That(CephReportView.ApplyRefusals(healthy with { Flags = [new CephFlagDto { Name = "norebalance" }] }), Is.Not.Empty);
                Assert.That(CephReportView.ApplyRefusals(healthy with
                {
                    Pgs = new CephPgSummaryDto { States = [new CephPgStateDto { State = "active+undersized+degraded", Count = 3 }] }
                }), Is.Not.Empty);
            });
        }

        void CheckLabel_WhenCephCheckGiven_ShouldBeShortFrench()
        {
            var fautes = new List<string>();
            foreach (var (check, expected) in CheckLabel_WhenCephCheckGiven_ShouldBeShortFrenchCases)
            {
                try { Check(check, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({check}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string check, string expected)
            {
                Assert.That(CephReportView.CheckLabel(check), Is.EqualTo(expected));
            }
        }

        void ToTreat_ShouldFlagHealthOsdsSpaceAndPools()
        {
            var thresholds = CephCapacityThresholds.Default;
            Assert.Multiple(() =>
            {
                Assert.That(CephReportView.ToTreat(Report(Pool(CephPgAdvice.Ok, 128, 128)), thresholds), Is.False);
                Assert.That(CephReportView.ToTreat(Report(Pool(CephPgAdvice.Increase, 128, 256)), thresholds), Is.True);
                Assert.That(CephReportView.ToTreat(Report() with { Health = "HEALTH_WARN" }, thresholds), Is.True);
                Assert.That(CephReportView.ToTreat(Report() with { OsdsInFault = [new CephOsdDto { Name = "osd.0", Status = "up", In = false }] }, thresholds), Is.True);
                Assert.That(CephReportView.ToTreat(Report() with { Capacity = new CephCapacityDto { Total = 100, Used = 95 } }, thresholds), Is.True);
                Assert.That(CephReportView.ToTreat(Report() with { Available = false }, thresholds), Is.False, "pas de Ceph : rien à traiter");
            });
        }

        void CheckLabel_WhenTheCodeIsKnownByThePageWords_ShouldGiveItsShortLabelWithTheCount() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephReportView.CheckLabel("BLUESTORE_SLOW_OP_ALERT : 5 OSD(s) experiencing slow operations in BlueStore"),
                    Is.EqualTo($"{CephWords.Check("BLUESTORE_SLOW_OP_ALERT")} (5)"));
                Assert.That(CephReportView.CheckLabel("MDS_INSUFFICIENT_STANDBY : insufficient standby MDS daemons available"),
                    Is.EqualTo(CephWords.Check("MDS_INSUFFICIENT_STANDBY")));
                Assert.That(CephReportView.CheckLabel("SOMETHING_NEW : 2 things"), Is.EqualTo("SOMETHING_NEW : 2 things"));
            });

        void PgTarget_WhenFineOrLeftToTheAutoscalerOrUnknown_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephReportView.PgTarget(Pool(CephPgAdvice.Ok, 128, 128)), Is.Null);
                Assert.That(CephReportView.PgTarget(Pool(CephPgAdvice.Increase, 128, 256, autoscale: "on")), Is.Null);
                Assert.That(CephReportView.PgTarget(Pool(CephPgAdvice.Increase, 128, 0)), Is.Null);
            });
        }

        void PgTarget_WhenAStrongIncreaseMovesData_ShouldProposeTheFirstStepOnly() =>
            Assert.That(CephReportView.PgTarget(Pool(CephPgAdvice.StrongIncrease, 32, 512, backfill: 1000, steps: [64, 128, 256, 512])), Is.EqualTo(64));

        void PgTarget_ShouldProposeTheRecommendation() => Assert.That(CephReportView.PgTarget(Pool(CephPgAdvice.Increase, 128, 256)), Is.EqualTo(256));
    }

    private static readonly (string check, string expected)[] CheckLabel_WhenCephCheckGiven_ShouldBeShortFrenchCases =
    [
        ("OSDMAP_FLAGS : noout flag(s) set", "Flags posés : noout"),
        ("OSDMAP_FLAGS : noout,noscrub flag(s) set", "Flags posés : noout, noscrub"),
        ("POOL_TOO_FEW_PGS : 1 pools have too few placement groups", "1 pool avec trop peu de PG"),
        ("POOL_TOO_FEW_PGS : 3 pools have too few placement groups", "3 pools avec trop peu de PG"),
        ("POOL_TOO_MANY_PGS : 2 pools have too many placement groups", "2 pools avec trop de PG"),
        ("OSD_DOWN : 2 osds down", "OSD hors service : 2"),
        ("NEW_CODE : something new", "NEW_CODE : something new"),
    ];
}
