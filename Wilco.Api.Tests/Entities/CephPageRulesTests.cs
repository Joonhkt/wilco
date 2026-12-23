using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph page: segmented rings, slow OSDs, host with a lagging version, alert cards, recovery.</summary>
[TestFixture]
public sealed class CephPageRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 9, 10, 0, 0, TimeSpan.Zero);

    private static readonly (int ageSeconds, bool expected)[] IsStale_WhenTheReadIsOfSomeAge_ShouldRefreshOnlyBeyondTheSettingCases =
    [
        (0, false),
        (59, false),
        (60, false),
        (61, true),
        (3600, true),
        (-30, false),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SlowOsds_WhenCephNamesSlowOsdsInAnAlert_ShouldCountThemOnceWithTheSlowLatencies", SlowOsds_WhenCephNamesSlowOsdsInAnAlert_ShouldCountThemOnceWithTheSlowLatencies),
            ("SlowOsds_ShouldKeepThoseAtTheThresholdInOsdNumberOrder", SlowOsds_ShouldKeepThoseAtTheThresholdInOsdNumberOrder),
            ("IsStale_WhenTheReadIsOfSomeAge_ShouldRefreshOnlyBeyondTheSetting", IsStale_WhenTheReadIsOfSomeAge_ShouldRefreshOnlyBeyondTheSetting),
            ("AlertKindAndCount_ShouldFollowTheCheck", AlertKindAndCount_ShouldFollowTheCheck),
            ("Segments_WhenSeveral_ShouldSplitTheRingInEqualArcsWithGaps", Segments_WhenSeveral_ShouldSplitTheRingInEqualArcsWithGaps),
            ("Arc_ShouldDrawThePortionBetweenTwoFractions", Arc_ShouldDrawThePortionBetweenTwoFractions),
            ("KeepRereading_ShouldStopWhenCephIsHealthyAgainOrAfterTheDuration", KeepRereading_ShouldStopWhenCephIsHealthyAgainOrAfterTheDuration),
            ("Segments_WhenOneOrNone_ShouldDrawTheWholeRingOrNothing", Segments_WhenOneOrNone_ShouldDrawTheWholeRingOrNothing),
            ("VersionsText_WhenHostsDiffer_ShouldShowThemAllOldestFirst", VersionsText_WhenHostsDiffer_ShouldShowThemAllOldestFirst),
            ("RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting (0, false)", () => RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(0, false)),
            ("RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting (5, false)", () => RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(5, false)),
            ("RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting (6, true)", () => RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(6, true)),
            ("RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting (50, true)", () => RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(50, true)),
            ("RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting (-30, false)", () => RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(-30, false)),
            ("IsStale_WhenTheSettingIsNegative_ShouldTreatItAsZero", IsStale_WhenTheSettingIsNegative_ShouldTreatItAsZero),
            ("OsdRowActions_WhenTheOsdRunsOrIsStopped_ShouldShowTheReversibleGesturesBeforeTheDestructiveOnes", OsdRowActions_WhenTheOsdRunsOrIsStopped_ShouldShowTheReversibleGesturesBeforeTheDestructiveOnes),
            ("Home_WhenThePresenceIsUnreadable_ShouldNeverSayNoCeph", Home_WhenThePresenceIsUnreadable_ShouldNeverSayNoCeph));

        void Home_WhenThePresenceIsUnreadable_ShouldNeverSayNoCeph()
        {
            CephDatacenterDto Dc(string id, bool installed, string? error = null, bool known = false) =>
                new() { Datacenter = new DatacenterRef(id, id, default), Installed = installed, Error = error, KnownInstalled = known };
            var (withCeph, pending) = CephPageRules.Home([
                Dc("lu", true), Dc("sans", false), Dc("entree-coupee", false, "502", known: true), Dc("jamais-lu", false, "502")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(withCeph.Select(d => d.Datacenter.Id), Is.EqualTo(new[] { "lu", "entree-coupee" }));
                Assert.That(pending.Select(d => d.Datacenter.Id), Is.EqualTo(new[] { "jamais-lu" }));
            });
        }

        void OsdRowActions_WhenTheOsdRunsOrIsStopped_ShouldShowTheReversibleGesturesBeforeTheDestructiveOnes() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.OsdRowActions(new CephOsdDto { Id = 1, Name = "osd.1", Status = "up", In = true }),
                    Is.EqualTo(new[] { CephOsdAction.Restart, CephOsdAction.Stop, CephOsdAction.Out, CephOsdAction.Recreate, CephOsdAction.Remove }), "en marche : Arrêter, Sortir");
                Assert.That(CephPageRules.OsdRowActions(new CephOsdDto { Id = 2, Name = "osd.2", Status = "down" }),
                    Is.EqualTo(new[] { CephOsdAction.Restart, CephOsdAction.Start, CephOsdAction.In, CephOsdAction.Recreate, CephOsdAction.Remove }), "arrêté et sorti : Démarrer, Remettre");
            });

        void SlowOsds_WhenCephNamesSlowOsdsInAnAlert_ShouldCountThemOnceWithTheSlowLatencies()
        {
            CephOsdDto Osd(int id, double? apply) => new() { Id = id, Name = $"osd.{id}", ApplyLatencyMs = apply };
            CephOsdHostDto[] hosts = [new() { Name = "pve-01", Osds = [Osd(0, 2), Osd(1, 80), Osd(3, 5), Osd(13, 4)] }];
            CephCheckDto alert = new()
            {
                Code = "BLUESTORE_SLOW_OP_ALERT", Message = "2 OSD(s) experiencing slow operations in BlueStore", Count = 2,
                Details = ["osd.1 observed slow operation indications in BlueStore", "osd.3 observed slow operation indications in BlueStore"]
            };
            var slow = CephPageRules.SlowOsds(hosts, 50, [alert]);

            Assert.Multiple(() =>
            {
                Assert.That(slow.Select(o => o.Name), Is.EqualTo(new[] { "osd.1", "osd.3" }), "osd.13 n'est pas osd.1");
                Assert.That(CephPageRules.AlertCount(alert, slow.Count), Is.EqualTo(2));
                Assert.That(CephPageRules.AlertCount(alert with { Code = "OSD_DOWN", Count = 4 }, slow.Count), Is.EqualTo(4));
            });
        }

        void SlowOsds_ShouldKeepThoseAtTheThresholdInOsdNumberOrder()
        {
            CephOsdDto Osd(int id, double? apply, double? commit) => new() { Id = id, Name = $"osd.{id}", ApplyLatencyMs = apply, CommitLatencyMs = commit };
            CephOsdHostDto[] hosts =
            [
                new() { Name = "pve-01", Osds = [Osd(0, 2, 3), Osd(1, 50, 10)] },
                new() { Name = "pve-02", Osds = [Osd(7, 18, 72), Osd(8, null, null)] }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.SlowOsds(hosts, 50).Select(o => o.Name), Is.EqualTo(new[] { "osd.1", "osd.7" }), "par numéro, pas par latence : l'ordre ne change pas d'une lecture à l'autre");
                Assert.That(CephPageRules.SlowOsds(hosts, 0), Is.Empty, "seuil nul : aucun OSD signalé");
            });
        }

        void IsStale_WhenTheReadIsOfSomeAge_ShouldRefreshOnlyBeyondTheSetting()
        {
            var fautes = new List<string>();
            foreach (var (ageSeconds, expected) in IsStale_WhenTheReadIsOfSomeAge_ShouldRefreshOnlyBeyondTheSettingCases)
            {
                try { Check(ageSeconds, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({ageSeconds}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int ageSeconds, bool expected)
            {
                Assert.That(CephPageRules.IsStale(_Now.AddSeconds(-ageSeconds), _Now, 60), Is.EqualTo(expected));
            }
        }

        void AlertKindAndCount_ShouldFollowTheCheck()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.AlertKind("OSDMAP_FLAGS"), Is.EqualTo(CephAlertKind.Flags));
                Assert.That(CephPageRules.AlertKind("POOL_TOO_FEW_PGS"), Is.EqualTo(CephAlertKind.PoolPgs));
                Assert.That(CephPageRules.AlertKind("PG_DEGRADED"), Is.EqualTo(CephAlertKind.Other));
                Assert.That(CephPageRules.AlertCount(new CephCheckDto { Code = "PG_DEGRADED", Message = "m", Count = 3 }), Is.EqualTo(3));
                Assert.That(CephPageRules.AlertCount(new CephCheckDto { Code = "OSDMAP_FLAGS", Message = "m" }), Is.EqualTo(1));
                Assert.That(CephPageRules.AlertCount(new CephCheckDto { Code = "OSDMAP_FLAGS", Message = "m", Count = 17 }, 0, 2), Is.EqualTo(2), "nombre de flags, pas le compteur de Ceph");
            });
        }

        void Segments_WhenSeveral_ShouldSplitTheRingInEqualArcsWithGaps()
        {
            var arcs = CephPageRules.Segments(4, 100, 2);

            Assert.Multiple(() =>
            {
                Assert.That(arcs.Select(a => a.Length), Is.All.EqualTo(23));
                Assert.That(arcs.Select(a => a.Rest), Is.All.EqualTo(77));
                Assert.That(arcs.Select(a => a.Offset), Is.EqualTo(new[] { -1.0, -26, -51, -76 }), "chaque arc centré dans son quart");
                Assert.That(arcs[0].DashArray, Is.EqualTo("23 77"));
                Assert.That(arcs[1].DashOffset, Is.EqualTo("-26"));
            });
        }

        void Arc_ShouldDrawThePortionBetweenTwoFractions()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.Arc(0, 0.5, 100, 2), Is.EqualTo(new RingArc(48, 52, -1)));
                Assert.That(CephPageRules.Arc(0.5, 1, 100, 2), Is.EqualTo(new RingArc(48, 52, -51)));
                Assert.That(CephPageRules.Arc(0, 1, 100, 2), Is.EqualTo(new RingArc(100, 0, 0)), "le tour complet, sans espace");
                Assert.That(CephPageRules.Arc(0.4, 0.4, 100, 2), Is.Null);
            });
        }

        void KeepRereading_ShouldStopWhenCephIsHealthyAgainOrAfterTheDuration()
        {
            var since = new DateTimeOffset(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.KeepRereading(CephLevel.Watch, since, since.AddMinutes(4), 15), Is.True, "PG pas encore revenus");
                Assert.That(CephPageRules.KeepRereading(CephLevel.Ok, since, since.AddMinutes(4), 15), Is.False);
                Assert.That(CephPageRules.KeepRereading(CephLevel.Watch, since, since.AddMinutes(15), 15), Is.False);
            });
        }

        void Segments_WhenOneOrNone_ShouldDrawTheWholeRingOrNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.Segments(1, 100, 2), Is.EqualTo(new[] { new RingArc(100, 0, 0) }));
                Assert.That(CephPageRules.Segments(0, 100, 2), Is.Empty);
                Assert.That(CephPageRules.Segments(100, 100, 2).Select(a => a.Length), Is.All.EqualTo(0.5), "trop d'arcs : la moitié de chaque pas reste tracée");
            });
        }

        void VersionsText_WhenHostsDiffer_ShouldShowThemAllOldestFirst() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephPageRules.VersionsText(["19.2.3", "19.2.10", "19.2.3", "19.2.2"]), Is.EqualTo("19.2.2 / 19.2.3 / 19.2.10"));
                Assert.That(CephPageRules.VersionsText(["19.2.3"]), Is.EqualTo("19.2.3"));
                Assert.That(CephPageRules.VersionsText([]), Is.Null);
            });

        void RereadsOnOpen_WhenTheReadIsSomeSecondsOld_ShouldNotWaitForTheSixtySecondSetting(int ageSeconds, bool expected) =>
            // A stopped OSD stayed "9/9" for more than 20 s on opening (reading less than 60 s old served as is).
            Assert.That(CephPageRules.RereadsOnOpen(_Now.AddSeconds(-ageSeconds), _Now), Is.EqualTo(expected));

        void IsStale_WhenTheSettingIsNegative_ShouldTreatItAsZero() =>
            Assert.That(CephPageRules.IsStale(_Now.AddSeconds(-1), _Now, -5), Is.True);
    }

    [Test]
    public void SteadyLatency_WhenOneSpikeAmongReadings_ShouldKeepTheMedian()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.SteadyLatency(58, [22, 25, 30]), Is.EqualTo(27.5));
            Assert.That(CephPageRules.SteadyLatency(58, [60, 70]), Is.EqualTo(60));
            Assert.That(CephPageRules.SteadyLatency(40, null), Is.EqualTo(40));
            Assert.That(CephPageRules.SteadyLatency(null, []), Is.Null);
        });
    }

    [Test]
    public void IsSlow_WhenReadingSpikesButSteadyLatencyIsLow_ShouldNotBeSlow()
    {
        // Reading at 58 ms, measures at 22-30 ms; Health said "6 slow OSDs", the Ceph page "17-30 ms".
        var spike = new CephOsdDto { Id = 0, Name = "osd.0", ApplyLatencyMs = 58, CommitLatencyMs = 58, SteadyLatencyMs = 27.5 };
        var slow = new CephOsdDto { Id = 1, Name = "osd.1", ApplyLatencyMs = 23, CommitLatencyMs = 23, SteadyLatencyMs = 60 };
        var unsampled = new CephOsdDto { Id = 2, Name = "osd.2", ApplyLatencyMs = 12, CommitLatencyMs = 55 };
        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.IsSlow(spike, 50), Is.False);
            Assert.That(CephPageRules.IsSlow(slow, 50), Is.True);
            Assert.That(CephPageRules.IsSlow(unsampled, 50), Is.True);
            Assert.That(CephPageRules.LatencyText(slow), Does.Contain("23 / 23 ms").And.Contain("60"));
            Assert.That(CephPageRules.LatencyText(unsampled), Is.EqualTo(CephPageRules.LatencyText(unsampled with { SteadyLatencyMs = 55 })));
        });
    }

    [Test]
    public void LatencyText_WhenTheOsdIsDown_ShouldShowNoLatencyAndNotBeSlow()
    {
        // osd.2 stopped, the row kept "29 / 29 ms (median 28 ms)" next to a usage of "—".
        var down = new CephOsdDto { Id = 2, Name = "osd.2", Status = "down", ApplyLatencyMs = 80, CommitLatencyMs = 80, SteadyLatencyMs = 75 };
        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.LatencyText(down), Is.EqualTo("—"));
            Assert.That(CephPageRules.IsSlow(down, 50), Is.False);
            Assert.That(CephPageRules.SlowOsds([new CephOsdHostDto { Name = "pve-demo3", Osds = [down] }], 50), Is.Empty);
            Assert.That(CephPageRules.IsSlow(down with { Status = "up" }, 50), Is.True);
        });
    }

    [Test]
    public void KeptChoice_WhenTheChecksTabVanishes_ShouldFallBackToTheOsdTab()
    {
        string[] withChecks = ["osds", "pools", "rules", "checks", "mon"];
        string[] withoutChecks = ["osds", "pools", "rules", "mon"];

        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.KeptChoice("checks", withChecks, "osds"), Is.EqualTo("checks"), "l'onglet existe encore : gardé");
            Assert.That(CephPageRules.KeptChoice("checks", withoutChecks, "osds"), Is.EqualTo("osds"), "plus d'alertes : retour sur OSD");
            Assert.That(CephPageRules.KeptChoice("pools", withoutChecks, "osds"), Is.EqualTo("pools"));
        });
    }

    [Test]
    public void KeptChoice_WhenTheFlagIsNoLongerOffered_ShouldEmptyTheMenu()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.KeptChoice("noout", ["noout", "norebalance"], ""), Is.EqualTo("noout"));
            Assert.That(CephPageRules.KeptChoice("noout", ["norebalance"], ""), Is.EqualTo(""), "le flag vient d'être posé : il n'est plus dans la liste");
            Assert.That(CephPageRules.KeptChoice("", ["norebalance"], ""), Is.EqualTo(""));
        });
    }
}
