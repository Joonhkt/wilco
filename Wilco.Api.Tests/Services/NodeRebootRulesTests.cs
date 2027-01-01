using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class NodeRebootRulesTests
{
    private const long _Before = 97_800;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Decide_WhenTheUptimeBeforeIsUnknown_ShouldOnlyTrustTheProbe", Decide_WhenTheUptimeBeforeIsUnknown_ShouldOnlyTrustTheProbe),
            ("NextFailures_WhenTwoLossesAreSeparatedByAnAnswer_ShouldNotProveTheStop", NextFailures_WhenTwoLossesAreSeparatedByAnAnswer_ShouldNotProveTheStop),
            ("NextFailures_WhenTwoLossesFollowEachOther_ShouldProveTheStop", NextFailures_WhenTwoLossesFollowEachOther_ShouldProveTheStop),
            ("Reference_WhenAnEarlierReadingComesBack_ShouldNotProveAReboot", Reference_WhenAnEarlierReadingComesBack_ShouldNotProveAReboot),
            ("StillRunning_WhenTheStopWasSeen_ShouldNotBelieveTheUptimeFromBefore", StillRunning_WhenTheStopWasSeen_ShouldNotBelieveTheUptimeFromBefore),
            ("Decide_WhenTheReadingIsImpossibleAlone_ShouldWait", Decide_WhenTheReadingIsImpossibleAlone_ShouldWait),
            ("Decide_WhenTheClusterShowsOfflineButTheProbeAnswersWithTheSameUptime_ShouldWait", Decide_WhenTheClusterShowsOfflineButTheProbeAnswersWithTheSameUptime_ShouldWait),
            ("Decide_WhenTheNodeAnswersWithALongerUptime_ShouldWait", Decide_WhenTheNodeAnswersWithALongerUptime_ShouldWait),
            ("Decide_WhenTheProbeFailedOnce_ShouldWait", Decide_WhenTheProbeFailedOnce_ShouldWait),
            ("Decide_WhenTheProbeFailedTwiceInARow_ShouldBeStopped", Decide_WhenTheProbeFailedTwiceInARow_ShouldBeStopped),
            ("Decide_WhenTheUptimeIsShorterThanBefore_ShouldBeRestarted", Decide_WhenTheUptimeIsShorterThanBefore_ShouldBeRestarted),
            ("Decide_WhenTheUptimeIsShorterEvenWithoutProbeFailure_ShouldBeRestarted", Decide_WhenTheUptimeIsShorterEvenWithoutProbeFailure_ShouldBeRestarted),
            ("Decide_WhenTheProbeAnswersAgainAfterFailures_ShouldWaitForAProof", Decide_WhenTheProbeAnswersAgainAfterFailures_ShouldWaitForAProof),
            ("OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading (true, 50L, 50L)", () => OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading(true, 50L, 50L)),
            ("OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading (false, 50L, null)", () => OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading(false, 50L, null)),
            ("OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading (null, 50L, null)", () => OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading(null, 50L, null)),
            ("IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits (NodeStopVerdict.Waiting, false)", () => IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits(NodeStopVerdict.Waiting, false)),
            ("IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits (NodeStopVerdict.Stopped, true)", () => IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits(NodeStopVerdict.Stopped, true)),
            ("IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits (NodeStopVerdict.Restarted, true)", () => IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits(NodeStopVerdict.Restarted, true)),
            ("Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting (1, 3, false)", () => Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting(1, 3, false)),
            ("Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting (3, 3, true)", () => Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting(3, 3, true)),
            ("Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting (3, 4, false)", () => Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting(3, 4, false)));

        void Decide_WhenTheUptimeBeforeIsUnknown_ShouldOnlyTrustTheProbe()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeRebootRules.Decide(0, 30, true, 0, 2), Is.EqualTo(NodeStopVerdict.Waiting));
                Assert.That(NodeRebootRules.Decide(0, null, false, 2, 2), Is.EqualTo(NodeStopVerdict.Stopped));
            });
        }

        void NextFailures_WhenTwoLossesAreSeparatedByAnAnswer_ShouldNotProveTheStop()
        {
            var failures = NodeRebootRules.NextFailures(false, 0);
            failures = NodeRebootRules.NextFailures(true, failures);
            failures = NodeRebootRules.NextFailures(false, failures);

            Assert.That(failures, Is.EqualTo(1));
            Assert.That(NodeRebootRules.Unreachable(false, failures, 2), Is.False);
        }

        void NextFailures_WhenTwoLossesFollowEachOther_ShouldProveTheStop()
        {
            var failures = NodeRebootRules.NextFailures(false, NodeRebootRules.NextFailures(false, 0));

            Assert.That(NodeRebootRules.Unreachable(false, failures, 2), Is.True);
        }

        void Decide_WhenTheReadingIsImpossibleAlone_ShouldWait() =>
            Assert.That(NodeRebootRules.Decide(_Before, null, true, 0, 2), Is.EqualTo(NodeStopVerdict.Waiting));

        void Decide_WhenTheClusterShowsOfflineButTheProbeAnswersWithTheSameUptime_ShouldWait() =>
            Assert.That(NodeRebootRules.Decide(_Before, NodeRebootRules.OnlineUptime(false, 0), true, 0, 2), Is.EqualTo(NodeStopVerdict.Waiting));

        void Decide_WhenTheNodeAnswersWithALongerUptime_ShouldWait() =>
            Assert.That(NodeRebootRules.Decide(_Before, _Before + 60, true, 0, 2), Is.EqualTo(NodeStopVerdict.Waiting));

        void Decide_WhenTheProbeFailedOnce_ShouldWait() =>
            Assert.That(NodeRebootRules.Decide(_Before, null, false, 1, 2), Is.EqualTo(NodeStopVerdict.Waiting));

        void Decide_WhenTheProbeFailedTwiceInARow_ShouldBeStopped() =>
            Assert.That(NodeRebootRules.Decide(_Before, null, false, 2, 2), Is.EqualTo(NodeStopVerdict.Stopped));

        void StillRunning_WhenTheStopWasSeen_ShouldNotBelieveTheUptimeFromBefore()
        {
            // Back for a second, the node is still given the 5h16 of before its restart.
            Assert.Multiple(() =>
            {
                Assert.That(NodeRebootRules.StillRunning(stopSeen: true, online: true, restarted: false), Is.False);
                Assert.That(NodeRebootRules.StillRunning(stopSeen: false, online: true, restarted: false), Is.True, "stop never seen");
                Assert.That(NodeRebootRules.StillRunning(stopSeen: false, online: null, restarted: false), Is.False, "unreadable");
            });
        }

        void Reference_WhenAnEarlierReadingComesBack_ShouldNotProveAReboot()
        {
            // Asked at 2h58 of uptime; ten seconds later, a reading says 2h57: the node still runs.
            var reference = NodeRebootRules.Reference(10_680, TimeSpan.FromSeconds(10));
            Assert.Multiple(() =>
            {
                Assert.That(NodeRebootRules.Restarted(reference, 10_620), Is.False);
                Assert.That(NodeRebootRules.Restarted(NodeRebootRules.Reference(10_680, TimeSpan.FromSeconds(60)), 25), Is.True, "started since");
                Assert.That(NodeRebootRules.Reference(0, TimeSpan.FromSeconds(60)), Is.Zero, "unknown");
            });
        }

        void Decide_WhenTheUptimeIsShorterThanBefore_ShouldBeRestarted() =>
            Assert.That(NodeRebootRules.Decide(_Before, 120, true, 0, 2), Is.EqualTo(NodeStopVerdict.Restarted));

        void Decide_WhenTheUptimeIsShorterEvenWithoutProbeFailure_ShouldBeRestarted() =>
            Assert.That(NodeRebootRules.Decide(_Before, 5, false, 1, 2), Is.EqualTo(NodeStopVerdict.Restarted));

        void Decide_WhenTheProbeAnswersAgainAfterFailures_ShouldWaitForAProof() =>
            Assert.That(NodeRebootRules.Decide(_Before, _Before + 5, true, 2, 2), Is.EqualTo(NodeStopVerdict.Waiting));

        void OnlineUptime_WhenTheNodeIsNotSeenOnline_ShouldBeNoReading(bool? online, long uptime, long? expected) =>
            Assert.That(NodeRebootRules.OnlineUptime(online, uptime), Is.EqualTo(expected));

        void IsConfirmed_WhenTheVerdictIsAProof_ShouldAllowTheReturnWaits(NodeStopVerdict verdict, bool expected) =>
            Assert.That(NodeRebootRules.IsConfirmed(verdict), Is.EqualTo(expected));

        void Unreachable_WhenTheThresholdIsSet_ShouldFollowTheSetting(int failures, int toConfirm, bool expected) =>
            Assert.That(NodeRebootRules.Unreachable(false, failures, toConfirm), Is.EqualTo(expected));
    }
}
