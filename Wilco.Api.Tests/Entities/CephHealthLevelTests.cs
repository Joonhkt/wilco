using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Single rule for Ceph health on screen (overview tile, Ceph page, dialog of an OSD): degraded data in red,
///     "To watch" only for a plain HEALTH_WARN.
/// </summary>
[TestFixture]
public sealed class CephHealthLevelTests
{
    private static readonly (string? health, int total, int clean, int osdsDown, int monsDown, CephLevel expected)[] Of_WhenDataIsDegraded_ShouldSayDegradedRatherThanWatchCases =
    [
        ("HEALTH_OK", 128, 128, 0, 0, CephLevel.Ok),
        ("HEALTH_WARN", 128, 128, 0, 0, CephLevel.Watch),
        ("HEALTH_WARN", 137, 0, 3, 0, CephLevel.Degraded),
        ("HEALTH_WARN", 128, 128, 1, 0, CephLevel.Degraded),
        ("HEALTH_WARN", 128, 128, 0, 1, CephLevel.Degraded),
        ("HEALTH_ERR", 128, 128, 0, 0, CephLevel.Error),
        ("HEALTH_ERR", 137, 0, 3, 1, CephLevel.Error),
        (null, 0, 0, 0, 0, CephLevel.Unknown),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenPgsAreOnlyMovingWithAllTheirCopies_ShouldSayWatchRatherThanDegraded", Of_WhenPgsAreOnlyMovingWithAllTheirCopies_ShouldSayWatchRatherThanDegraded),
            ("Of_WhenGivenTheOverviewOrTheDatacenterSummary_ShouldAgree", Of_WhenGivenTheOverviewOrTheDatacenterSummary_ShouldAgree),
            ("Of_WhenDataIsDegraded_ShouldSayDegradedRatherThanWatch", Of_WhenDataIsDegraded_ShouldSayDegradedRatherThanWatch),
            ("IsActiveDegraded_WhenAPgOnlyMissesACopy_ShouldAcceptIt", IsActiveDegraded_WhenAPgOnlyMissesACopy_ShouldAcceptIt),
            ("WordAndTone_WhenDegradedOrInError_ShouldBeRed", WordAndTone_WhenDegradedOrInError_ShouldBeRed));

        void Of_WhenPgsAreOnlyMovingWithAllTheirCopies_ShouldSayWatchRatherThanDegraded()
        {
            // Never "Degraded" in red for a HEALTH_WARN (slow operations) with 9/9 OSDs and PGs in
            // backfill_wait / backfilling: moved, but with all their copies (misplaced, not degraded).
            var datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test);
            var overview = new CephOverviewDto
            {
                Datacenter = datacenter, Installed = true, Health = "HEALTH_WARN", Osds = new CephOsdCountsDto { Total = 9, Up = 9, In = 9 },
                Monitors = [new CephMonDto { Name = "a", InQuorum = true }],
                Pgs = new CephPgSummaryDto
                {
                    Total = 233,
                    States =
                    [
                        new CephPgStateDto { State = "active+clean", Count = 218 }, new CephPgStateDto { State = "active+remapped+backfill_wait", Count = 12 },
                        new CephPgStateDto { State = "active+remapped+backfilling", Count = 2 }, new CephPgStateDto { State = "active+clean+remapped", Count = 1 }
                    ]
                }
            };
            var summary = new CephDatacenterDto
            {
                Datacenter = datacenter, Installed = true, Health = "HEALTH_WARN", Osds = overview.Osds, PgsTotal = 233, PgsClean = 218, PgsComplete = 233
            };
            var degraded = overview with
            {
                Pgs = overview.Pgs with { Total = 234, States = [.. overview.Pgs.States, new CephPgStateDto { State = "active+undersized+degraded+remapped+backfill_wait", Count = 1 }] }
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephHealthLevel.Of(overview), Is.EqualTo(CephLevel.Watch));
                Assert.That(CephHealthLevel.Of(summary), Is.EqualTo(CephLevel.Watch));
                Assert.That(CephHealthLevel.Of(summary with { PgsComplete = null }), Is.EqualTo(CephLevel.Degraded), "ancien résumé sans le compte : règle d'avant");
                Assert.That(CephHealthLevel.Of(degraded), Is.EqualTo(CephLevel.Degraded), "une copie manque vraiment");
            });
        }

        void Of_WhenGivenTheOverviewOrTheDatacenterSummary_ShouldAgree()
        {
            var datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test);
            var overview = new CephOverviewDto
            {
                Datacenter = datacenter, Installed = true, Health = "HEALTH_WARN", Osds = new CephOsdCountsDto { Total = 9, Up = 6, In = 6 },
                Monitors = [new CephMonDto { Name = "a", InQuorum = true }, new CephMonDto { Name = "b", InQuorum = false }],
                Pgs = new CephPgSummaryDto { Total = 137, States = [new CephPgStateDto { State = "undersized+degraded+peered", Count = 137 }] }
            };
            var summary = new CephDatacenterDto
            {
                Datacenter = datacenter, Installed = true, Health = "HEALTH_WARN", Osds = overview.Osds, PgsTotal = 137, PgsClean = 0, MonsDown = 1
            };

            Assert.Multiple(() =>
            {
                Assert.That(CephHealthLevel.Of(overview), Is.EqualTo(CephLevel.Degraded), "labo : 0/137 PG sains, 3 OSD down");
                Assert.That(CephHealthLevel.Of(summary), Is.EqualTo(CephLevel.Degraded));
                Assert.That(CephHealthLevel.Of(overview with { Error = "timeout" }), Is.EqualTo(CephLevel.Unknown));
            });
        }

        void Of_WhenDataIsDegraded_ShouldSayDegradedRatherThanWatch()
        {
            var fautes = new List<string>();
            foreach (var (health, total, clean, osdsDown, monsDown, expected) in Of_WhenDataIsDegraded_ShouldSayDegradedRatherThanWatchCases)
            {
                try { Check(health, total, clean, osdsDown, monsDown, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({health}, {total}, {clean}, {osdsDown}, {monsDown}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? health, int total, int clean, int osdsDown, int monsDown, CephLevel expected)
            {
                Assert.That(CephHealthLevel.Of(health, total, clean, osdsDown, monsDown), Is.EqualTo(expected));
            }
        }

        void IsActiveDegraded_WhenAPgOnlyMissesACopy_ShouldAcceptIt()
        {
            var fautes = new List<string>();
            foreach (var (state, expected) in IsActiveDegraded_WhenAPgOnlyMissesACopy_ShouldAcceptItCases)
            {
                try { Check(state, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string state, bool expected)
            {
                Assert.That(CephPgStates.IsActiveDegraded(state), Is.EqualTo(expected));
            }
        }

        void WordAndTone_WhenDegradedOrInError_ShouldBeRed() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephHealthLevel.Word(CephLevel.Degraded), Is.EqualTo("Dégradé"));
                Assert.That(CephHealthLevel.Word(CephLevel.Watch), Is.EqualTo("À surveiller"));
                Assert.That(new[] { CephLevel.Degraded, CephLevel.Error }.Select(CephHealthLevel.Tone), Is.All.EqualTo("bad"));
                Assert.That(CephHealthLevel.Tone(CephLevel.Watch), Is.EqualTo("warn"));
                Assert.That(CephHealthLevel.Css(CephLevel.Degraded), Is.EqualTo("ceph-health-err"));
            });
    }

    private static readonly (string state, bool expected)[] IsActiveDegraded_WhenAPgOnlyMissesACopy_ShouldAcceptItCases =
    [
        ("active+undersized+degraded", true),
        ("active+recovering+degraded", true),
        ("active+remapped+backfill_wait", true),
        ("active+clean", true),
        ("undersized+degraded+peered", false),
        ("active+recovery_toofull+degraded", false),
        ("active+clean+inconsistent", false),
        ("down", false),
    ];
}
