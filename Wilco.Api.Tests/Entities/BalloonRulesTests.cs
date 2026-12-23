using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class BalloonRulesTests
{
    private const long Gib = 1024L * 1024 * 1024;

    private static readonly (long memory, long? balloon, bool running, bool stats, BalloonState expected)[] State_WhenFactsGiven_ShouldTellTheBalloonStateCases =
    [
        (8192L, 0L, true, true, BalloonState.Disabled),
        (8192L, null, true, true, BalloonState.NoMargin),
        (8192L, 8192L, true, true, BalloonState.NoMargin),
        (8192L, 2048L, true, false, BalloonState.NoDriver),
        (8192L, 2048L, true, true, BalloonState.Active),
        (8192L, 2048L, false, false, BalloonState.Active),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("State_WhenFactsGiven_ShouldTellTheBalloonState", State_WhenFactsGiven_ShouldTellTheBalloonState),
            ("HasStats_WhenBalloonInfoIsEmptyOrMissing_ShouldBeFalse", HasStats_WhenBalloonInfoIsEmptyOrMissing_ShouldBeFalse),
            ("For_WhenBalloonCheck_ShouldProposeEnableDynamicRamWithAGuestAction", For_WhenBalloonCheck_ShouldProposeEnableDynamicRamWithAGuestAction),
            ("ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds (8192L, 1.0, 125, 512L, 2048L)", () => ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(8192L, 1.0, 125, 512L, 2048L)),
            ("ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds (8192L, 0.1, 125, 512L, 2048L)", () => ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(8192L, 0.1, 125, 512L, 2048L)),
            ("ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds (8192L, 7.5, 125, 512L, 8192L)", () => ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(8192L, 7.5, 125, 512L, 8192L)),
            ("ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds (4096L, 2.0, 125, 512L, 3072L)", () => ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(4096L, 2.0, 125, 512L, 3072L)),
            ("ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds (1024L, 0.2, 125, 512L, 768L)", () => ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(1024L, 0.2, 125, 512L, 768L)),
            ("ReclaimableBytes_WhenUsedIsLow_ShouldBeAllocatedMinusUsedAndMargin", ReclaimableBytes_WhenUsedIsLow_ShouldBeAllocatedMinusUsedAndMargin),
            ("ReclaimableBytes_WhenMinimumIsAboveUsed_ShouldKeepTheMinimum", ReclaimableBytes_WhenMinimumIsAboveUsed_ShouldKeepTheMinimum),
            ("IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted (256L, 4096L, true)", () => IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted(256L, 4096L, true)),
            ("IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted (255L, 4096L, false)", () => IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted(255L, 4096L, false)),
            ("IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted (4096L, 4096L, true)", () => IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted(4096L, 4096L, true)),
            ("IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted (4097L, 4096L, false)", () => IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted(4097L, 4096L, false)),
            ("State_WhenNothingRead_ShouldBeUnknown", State_WhenNothingRead_ShouldBeUnknown),
            ("ReclaimableBytes_WhenUsedFillsTheVm_ShouldBeZero", ReclaimableBytes_WhenUsedFillsTheVm_ShouldBeZero),
            ("CanForce_WhenDriverMissing_ShouldRefuse", CanForce_WhenDriverMissing_ShouldRefuse),
            ("CanForce_WhenTargetUnderConfiguredMinimum_ShouldRefuse", CanForce_WhenTargetUnderConfiguredMinimum_ShouldRefuse),
            ("State_WhenRunningAndBalloonCurrentlyDisabled_ShouldStayDisabled", State_WhenRunningAndBalloonCurrentlyDisabled_ShouldStayDisabled),
            ("CanForce_WhenActiveAndTargetValid_ShouldAllow", CanForce_WhenActiveAndTargetValid_ShouldAllow));

        void State_WhenFactsGiven_ShouldTellTheBalloonState()
        {
            var fautes = new List<string>();
            foreach (var (memory, balloon, running, stats, expected) in State_WhenFactsGiven_ShouldTellTheBalloonStateCases)
            {
                try { Check(memory, balloon, running, stats, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({memory}, {balloon}, {running}, {stats}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(long memory, long? balloon, bool running, bool stats, BalloonState expected)
            {
                Assert.That(BalloonRules.State(new BalloonReading(memory, balloon, stats), running), Is.EqualTo(expected));
            }
        }

        void HasStats_WhenBalloonInfoIsEmptyOrMissing_ShouldBeFalse()
        {
            using var empty = JsonDocument.Parse("{}");
            using var full = JsonDocument.Parse("{\"actual\":1,\"total_mem\":2}");
            Assert.Multiple(() =>
            {
                Assert.That(BalloonRules.HasStats(null), Is.False);
                Assert.That(BalloonRules.HasStats(empty.RootElement.Clone()), Is.False);
                Assert.That(BalloonRules.HasStats(full.RootElement.Clone()), Is.True);
            });
        }

        void For_WhenBalloonCheck_ShouldProposeEnableDynamicRamWithAGuestAction()
        {
            var solution = HealthSolutionRules.For(BalloonRules.HealthCheck);
            var go = HealthSolutionRules.GoTarget(BalloonRules.HealthCheck, "/datacenters/dc1/nodes/pve1", null, ["/datacenters/dc1/vms/101"]);
            Assert.Multiple(() =>
            {
                Assert.That(solution?.Label, Is.EqualTo("Activer la RAM dynamique"));
                Assert.That(go?.Url, Is.EqualTo("/datacenters/dc1/vms/101?action=balloon"));
                Assert.That(HealthSolutionRules.Explanation(BalloonRules.HealthCheck), Is.Not.Empty);
            });
        }

        void ProposedMinimumMb_WhenUsedGiven_ShouldRoundToTheGigabyteWithinBounds(long memory, double usedGib, int coefficient, long margin, long expected) =>
            Assert.That(BalloonRules.ProposedMinimumMb(memory, (long)(usedGib * Gib), coefficient, margin), Is.EqualTo(expected));

        void ReclaimableBytes_WhenUsedIsLow_ShouldBeAllocatedMinusUsedAndMargin() =>
            Assert.That(BalloonRules.ReclaimableBytes(8 * Gib, 2 * Gib, 512), Is.EqualTo(8 * Gib - 2 * Gib - 512L * 1024 * 1024));

        void ReclaimableBytes_WhenMinimumIsAboveUsed_ShouldKeepTheMinimum() =>
            Assert.That(BalloonRules.ReclaimableBytes(8 * Gib, 1 * Gib, 512, minimumMb: 4096), Is.EqualTo(4 * Gib));

        void IsValidMinimum_WhenBetweenFloorAndMemory_ShouldBeAccepted(long minimum, long memory, bool expected) =>
            Assert.That(BalloonRules.IsValidMinimum(minimum, memory), Is.EqualTo(expected));

        void State_WhenNothingRead_ShouldBeUnknown() => Assert.That(BalloonRules.State(null, running: true), Is.EqualTo(BalloonState.Unknown));

        void ReclaimableBytes_WhenUsedFillsTheVm_ShouldBeZero() => Assert.That(BalloonRules.ReclaimableBytes(4 * Gib, 4 * Gib, 512), Is.Zero);

        void CanForce_WhenDriverMissing_ShouldRefuse() => Assert.That(BalloonRules.CanForce(BalloonState.NoDriver, 2048, 8192), Is.False);

        void CanForce_WhenTargetUnderConfiguredMinimum_ShouldRefuse() => Assert.That(BalloonRules.CanForce(BalloonState.Active, 256, 8192, 2048), Is.False);

        void State_WhenRunningAndBalloonCurrentlyDisabled_ShouldStayDisabled() => Assert.That(BalloonRules.State(new BalloonReading(8192, 0, false), true), Is.EqualTo(BalloonState.Disabled));

        void CanForce_WhenActiveAndTargetValid_ShouldAllow() => Assert.That(BalloonRules.CanForce(BalloonState.Active, 2048, 8192), Is.True);
    }
}
