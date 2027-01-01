using System.Text.Json;
using Entities.Models;
using Entities.Settings;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Node health checks: pvesr replication, ZFS pools, SMART and wear, LVM-thin metadata.</summary>
[TestFixture]
public sealed class NodeHealthRulesTests
{
    /// <summary>Default of the "sante.seuils.replication-retard" setting.</summary>
    private static readonly int _DefaultLateHours = (int)SettingRules.AsInteger(HealthSettings.ReplicationLateHours, HealthSettings.ReplicationLateHours.Default);

    private static readonly DateTimeOffset _Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Replication_ShouldSeparateFailedLateAndHealthyJobs", Replication_ShouldSeparateFailedLateAndHealthyJobs),
            ("SwapRatio_WhenSamplesHaveGapsOrNoSwap_ShouldUseTheLatestReadablePoint", SwapRatio_WhenSamplesHaveGapsOrNoSwap_ShouldUseTheLatestReadablePoint),
            ("AverageIoWait_WhenSamplesOlderOrEmpty_ShouldAverageOnlyTheLastHourValues", AverageIoWait_WhenSamplesOlderOrEmpty_ShouldAverageOnlyTheLastHourValues),
            ("IoWaitSeverity_WhenAverageReachesTheThreshold_ShouldWarn", IoWaitSeverity_WhenAverageReachesTheThreshold_ShouldWarn),
            ("ZfsHasErrors_ShouldSeeReadWriteAndChecksumErrorsAnywhereInTheTree", ZfsHasErrors_ShouldSeeReadWriteAndChecksumErrorsAnywhereInTheTree),
            ("ReplicaTargets_ShouldOnlyKeepSyncedEnabledJobsToOtherNodes", ReplicaTargets_ShouldOnlyKeepSyncedEnabledJobsToOtherNodes),
            ("Replication_WhenLateHoursIsSet_ShouldUseIt", Replication_WhenLateHoursIsSet_ShouldUseIt),
            ("""Wearout_ShouldReadNumbersAndIgnoreNotAvailable ("97", 97)""", () => Wearout_ShouldReadNumbersAndIgnoreNotAvailable("97", 97)),
            ("""Wearout_ShouldReadNumbersAndIgnoreNotAvailable ("14", 14)""", () => Wearout_ShouldReadNumbersAndIgnoreNotAvailable("14", 14)),
            ("""Wearout_ShouldReadNumbersAndIgnoreNotAvailable ("\"N/A\"", null)""", () => Wearout_ShouldReadNumbersAndIgnoreNotAvailable("\"N/A\"", null)),
            ("""Wearout_ShouldReadNumbersAndIgnoreNotAvailable ("\"88\"", 88)""", () => Wearout_ShouldReadNumbersAndIgnoreNotAvailable("\"88\"", 88)),
            ("Metadata_ShouldWarnAt75AndAlertAt90Percent (10, 100, null)", () => Metadata_ShouldWarnAt75AndAlertAt90Percent(10, 100, null)),
            ("Metadata_ShouldWarnAt75AndAlertAt90Percent (75, 100, HealthSeverity.Warning)", () => Metadata_ShouldWarnAt75AndAlertAt90Percent(75, 100, HealthSeverity.Warning)),
            ("Metadata_ShouldWarnAt75AndAlertAt90Percent (82, 100, HealthSeverity.Warning)", () => Metadata_ShouldWarnAt75AndAlertAt90Percent(82, 100, HealthSeverity.Warning)),
            ("Metadata_ShouldWarnAt75AndAlertAt90Percent (90, 100, HealthSeverity.Critical)", () => Metadata_ShouldWarnAt75AndAlertAt90Percent(90, 100, HealthSeverity.Critical)),
            ("Metadata_ShouldWarnAt75AndAlertAt90Percent (5, 0, null)", () => Metadata_ShouldWarnAt75AndAlertAt90Percent(5, 0, null)),
            ("""ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise ("ONLINE", null)""", () => ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise("ONLINE", null)),
            ("""ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise ("DEGRADED", HealthSeverity.Warning)""", () => ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise("DEGRADED", HealthSeverity.Warning)),
            ("""ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise ("FAULTED", HealthSeverity.Critical)""", () => ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise("FAULTED", HealthSeverity.Critical)),
            ("""ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise ("UNAVAIL", HealthSeverity.Critical)""", () => ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise("UNAVAIL", HealthSeverity.Critical)),
            ("ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise (null, null)", () => ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise(null, null)),
            ("""Smart_ShouldOnlyAlertOnARealFailure ("PASSED", null)""", () => Smart_ShouldOnlyAlertOnARealFailure("PASSED", null)),
            ("""Smart_ShouldOnlyAlertOnARealFailure ("OK", null)""", () => Smart_ShouldOnlyAlertOnARealFailure("OK", null)),
            ("""Smart_ShouldOnlyAlertOnARealFailure ("UNKNOWN", null)""", () => Smart_ShouldOnlyAlertOnARealFailure("UNKNOWN", null)),
            ("""Smart_ShouldOnlyAlertOnARealFailure ("FAILED!", HealthSeverity.Critical)""", () => Smart_ShouldOnlyAlertOnARealFailure("FAILED!", HealthSeverity.Critical)),
            ("WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining (80, null)", () => WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(80, null)),
            ("WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining (20, HealthSeverity.Warning)", () => WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(20, HealthSeverity.Warning)),
            ("WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining (14, HealthSeverity.Warning)", () => WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(14, HealthSeverity.Warning)),
            ("WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining (10, HealthSeverity.Critical)", () => WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(10, HealthSeverity.Critical)),
            ("WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining (null, null)", () => WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(null, null)),
            ("WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem (35, HealthSeverity.Warning)", () => WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem(35, HealthSeverity.Warning)),
            ("WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem (15, HealthSeverity.Critical)", () => WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem(15, HealthSeverity.Critical)),
            ("WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem (41, null)", () => WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem(41, null)),
            ("MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem (0.6, HealthSeverity.Warning)", () => MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem(0.6, HealthSeverity.Warning)),
            ("MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem (0.8, HealthSeverity.Critical)", () => MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem(0.8, HealthSeverity.Critical)),
            ("MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem (0.59, null)", () => MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem(0.59, null)));

        void Replication_ShouldSeparateFailedLateAndHealthyJobs()
        {
            var hour = (long)TimeSpan.FromHours(1).TotalSeconds;
            var now = _Now.ToUnixTimeSeconds();
            var (failed, late) = NodeHealthRules.Replication(
            [
                new PveReplicationJob { Id = "100-0", Guest = 100, Target = "pve2", FailCount = 3, Error = "storage 'zfs-fast' is not available", LastSync = 0 },
                new PveReplicationJob { Id = "101-0", Guest = 101, Target = "pve2", FailCount = 0, LastSync = now - 30 * hour },
                new PveReplicationJob { Id = "102-0", Guest = 102, Target = "pve2", FailCount = 0, LastSync = now - 600 },
                new PveReplicationJob { Id = "103-0", Guest = 103, Target = "pve2", FailCount = 5, Disabled = 1 },
                new PveReplicationJob { Id = "104-0", Guest = 104, Target = "pve2", Error = "zfs error: out of space", LastSync = now - 7200 }
            ], _Now, _DefaultLateHours);

            Assert.Multiple(() =>
            {
                Assert.That(failed.Select(j => j.Id), Is.EquivalentTo(new[] { "100-0", "104-0" }), "échecs ou erreur ; job désactivé ignoré");
                Assert.That(late.Select(j => j.Id), Is.EquivalentTo(new[] { "101-0" }), "plus de 24 h sans synchronisation");
            });
        }

        void SwapRatio_WhenSamplesHaveGapsOrNoSwap_ShouldUseTheLatestReadablePoint()
        {
            PveNodeRrdSample[] samples =
            [
                new() { Time = 10, SwapUsed = 100, SwapTotal = 1000 },
                new() { Time = 20, SwapUsed = 300, SwapTotal = 1000 },
                new() { Time = 30, SwapUsed = null, SwapTotal = null }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NodeHealthRules.SwapRatio(samples), Is.EqualTo(0.3).Within(1e-9));
                Assert.That(NodeHealthRules.SwapRatio([new PveNodeRrdSample { Time = 1, SwapUsed = 0, SwapTotal = 0 }]), Is.Null, "pas de swap");
                Assert.That(NodeHealthRules.SwapSeverity(0.2, 0.2), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(NodeHealthRules.SwapSeverity(0.19, 0.2), Is.Null);
                Assert.That(NodeHealthRules.SwapSeverity(null, 0.2), Is.Null);
            });
        }

        void AverageIoWait_WhenSamplesOlderOrEmpty_ShouldAverageOnlyTheLastHourValues()
        {
            var since = _Now.AddHours(-1).ToUnixTimeSeconds();
            PveNodeRrdSample[] samples =
            [
                new() { Time = since - 60, IoWait = 0.9 },
                new() { Time = since, IoWait = 0.1 },
                new() { Time = since + 60, IoWait = null },
                new() { Time = since + 120, IoWait = 0.3 }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(NodeHealthRules.AverageIoWait(samples, since), Is.EqualTo(0.2).Within(1e-9), "point d'avant l'heure et trou ignorés");
                Assert.That(NodeHealthRules.AverageIoWait([new PveNodeRrdSample { Time = since, IoWait = null }], since), Is.Null);
                Assert.That(NodeHealthRules.AverageIoWait([], since), Is.Null);
            });
        }

        void IoWaitSeverity_WhenAverageReachesTheThreshold_ShouldWarn()
        {
            var threshold = SettingRules.AsInteger(HealthSettings.NodeIoWaitPercent, HealthSettings.NodeIoWaitPercent.Default) / 100.0;

            Assert.Multiple(() =>
            {
                Assert.That(threshold, Is.EqualTo(0.2), "20 % par défaut");
                Assert.That(NodeHealthRules.IoWaitSeverity(0.25, threshold), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(NodeHealthRules.IoWaitSeverity(0.2, threshold), Is.EqualTo(HealthSeverity.Warning));
                Assert.That(NodeHealthRules.IoWaitSeverity(0.19, threshold), Is.Null);
                Assert.That(NodeHealthRules.IoWaitSeverity(null, threshold), Is.Null);
            });
        }

        void ZfsHasErrors_ShouldSeeReadWriteAndChecksumErrorsAnywhereInTheTree()
        {
            var clean = JsonSerializer.Deserialize<PveZfsDetail>("""{"children":[{"read":0,"write":0,"cksum":0,"children":[{"read":0,"write":0,"cksum":0}]}]}""", _Web);
            var bad = JsonSerializer.Deserialize<PveZfsDetail>("""{"children":[{"read":0,"write":0,"cksum":0,"children":[{"read":0,"write":0,"cksum":3}]}]}""", _Web);

            Assert.Multiple(() =>
            {
                Assert.That(NodeHealthRules.ZfsHasErrors(clean), Is.False);
                Assert.That(NodeHealthRules.ZfsHasErrors(bad), Is.True);
                Assert.That(NodeHealthRules.ZfsHasErrors(null), Is.False);
            });
        }

        void ReplicaTargets_ShouldOnlyKeepSyncedEnabledJobsToOtherNodes()
        {
            var targets = NodeHealthRules.ReplicaTargets(
            [
                new PveReplicationJob { Id = "100-0", Guest = 100, Target = "pve2", LastSync = 1_799_999_000 },
                new PveReplicationJob { Id = "100-1", Guest = 100, Target = "pve3", LastSync = 0 },
                new PveReplicationJob { Id = "100-2", Guest = 100, Target = "pve4", LastSync = 1_799_999_000, Disabled = 1 },
                new PveReplicationJob { Id = "101-0", Guest = 101, Target = "pve5", LastSync = 1_799_999_000 }
            ], 100, "pve1");

            Assert.That(targets, Is.EqualTo(new[] { "pve2" }));
        }

        void Replication_WhenLateHoursIsSet_ShouldUseIt()
        {
            var now = _Now.ToUnixTimeSeconds();
            PveReplicationJob[] jobs = [new PveReplicationJob { Id = "101-0", Guest = 101, Target = "pve2", LastSync = now - (long)TimeSpan.FromHours(7).TotalSeconds }];

            Assert.Multiple(() =>
            {
                Assert.That(NodeHealthRules.Replication(jobs, _Now, _DefaultLateHours).Late, Is.Empty, "7 h : pas en retard au seuil par défaut (24 h)");
                Assert.That(NodeHealthRules.Replication(jobs, _Now, lateHours: 6).Late.Select(j => j.Id), Is.EqualTo(new[] { "101-0" }));
                Assert.That(NodeHealthRules.Replication([jobs[0] with { RemoveJob = "full" }], _Now, lateHours: 6).Late, Is.Empty, "marquée à retirer : plus attendue");
            });
        }

        void Wearout_ShouldReadNumbersAndIgnoreNotAvailable(string json, int? expected)
        {
            using var document = JsonDocument.Parse(json);
            Assert.That(NodeHealthRules.Wearout(document.RootElement.Clone()), Is.EqualTo(expected));
        }

        void Metadata_ShouldWarnAt75AndAlertAt90Percent(long used, long size, HealthSeverity? expected)
        {
            var pool = new PveLvmThinPool { Lv = "data", Vg = "pve", MetadataUsed = used, MetadataSize = size };

            Assert.That(DiskHealthThresholds.Default.Metadata(NodeHealthRules.MetadataRatio(pool)), Is.EqualTo(expected));
        }

        void ZfsPool_ShouldWarnWhenDegradedAndAlertOtherwise(string? health, HealthSeverity? expected) =>
            Assert.That(NodeHealthRules.ZfsPool(health), Is.EqualTo(expected));

        void Smart_ShouldOnlyAlertOnARealFailure(string health, HealthSeverity? expected) =>
            Assert.That(NodeHealthRules.Smart(health), Is.EqualTo(expected));

        void WearoutSeverity_ShouldWarnAt20AndAlertAt10PercentRemaining(int? remaining, HealthSeverity? expected) =>
            Assert.That(DiskHealthThresholds.Default.Wearout(remaining), Is.EqualTo(expected));

        void WearoutSeverity_WhenThresholdsAreSet_ShouldUseThem(int remaining, HealthSeverity? expected) =>
            Assert.That(NodeHealthRules.WearoutSeverity(remaining, warning: 40, critical: 15), Is.EqualTo(expected));

        void MetadataSeverity_WhenThresholdsAreSet_ShouldUseThem(double ratio, HealthSeverity? expected) =>
            Assert.That(NodeHealthRules.MetadataSeverity(ratio, warning: 0.6, critical: 0.8), Is.EqualTo(expected));
    }

    private static readonly JsonSerializerOptions _Web = new(JsonSerializerDefaults.Web);
}
