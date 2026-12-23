using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Skip" a VM or a disk: when it is offered, which task to stop, cleanup reported.</summary>
[TestFixture]
public sealed class JobPassRulesTests
{
    private static readonly (JobState state, JobPassMode expected)[] Decide_WhenTheStepIsPassable_ShouldFollowItsStateCases =
    [
        (JobState.Pending, JobPassMode.BeforeStart),
        (JobState.Running, JobPassMode.StopTask),
        (JobState.Waiting, JobPassMode.None),
        (JobState.Ok, JobPassMode.None),
        (JobState.Error, JobPassMode.None),
        (JobState.Skipped, JobPassMode.None),
        (JobState.Cancelled, JobPassMode.None),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithCause_WhenPassedWhileItsQuestionWaits_ShouldKeepTheOriginalReason", WithCause_WhenPassedWhileItsQuestionWaits_ShouldKeepTheOriginalReason),
            ("Decide_WhenTheStepIsPassable_ShouldFollowItsState", Decide_WhenTheStepIsPassable_ShouldFollowItsState),
            ("Decide_WhenTheStepIsNotPassable_ShouldOfferNothing (JobState.Pending)", () => Decide_WhenTheStepIsNotPassable_ShouldOfferNothing(JobState.Pending)),
            ("Decide_WhenTheStepIsNotPassable_ShouldOfferNothing (JobState.Running)", () => Decide_WhenTheStepIsNotPassable_ShouldOfferNothing(JobState.Running)),
            ("TaskToStop_WhenTheHaRunsTheMigration_ShouldPreferTheRealMigration", TaskToStop_WhenTheHaRunsTheMigration_ShouldPreferTheRealMigration),
            ("TaskToStop_WhenOnlyTheStepTaskExists_ShouldStopIt", TaskToStop_WhenOnlyTheStepTaskExists_ShouldStopIt),
            ("TaskToStop_WhenNoTaskWasLaunched_ShouldReturnNull (null, null)", () => TaskToStop_WhenNoTaskWasLaunched_ShouldReturnNull(null, null)),
            ("""TaskToStop_WhenNoTaskWasLaunched_ShouldReturnNull ("", " ")""", () => TaskToStop_WhenNoTaskWasLaunched_ShouldReturnNull("", " ")),
            ("""CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue ("aborting phase 2 - cleanup resources")""", () => CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue("aborting phase 2 - cleanup resources")),
            ("""CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue ("migrate_cancel")""", () => CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue("migrate_cancel")),
            ("""CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue ("drive-scsi0: Cancelling block job")""", () => CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue("drive-scsi0: Cancelling block job")),
            ("""CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse ("ERROR: migration aborted")""", () => CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse("ERROR: migration aborted")),
            ("""CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse ("ERROR: unable to remove snapshot")""", () => CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse("ERROR: unable to remove snapshot")),
            ("""CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse ("freeing up memory on the target")""", () => CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse("freeing up memory on the target")),
            ("""CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse ("removing temporary file")""", () => CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse("removing temporary file")),
            ("""CleanupSignalled_WhenTheCleanupFailed_ShouldBeFalse ("ERROR: found stale volume copy 'local-lvm:vm-100-disk-0' on node 'pve2'")""", () => CleanupSignalled_WhenTheCleanupFailed_ShouldBeFalse("ERROR: found stale volume copy 'local-lvm:vm-100-disk-0' on node 'pve2'")),
            ("""CleanupSignalled_WhenTheCleanupFailed_ShouldBeFalse ("ERROR: removing local copy of 'local-lvm:vm-100-disk-0' failed - volume is busy")""", () => CleanupSignalled_WhenTheCleanupFailed_ShouldBeFalse("ERROR: removing local copy of 'local-lvm:vm-100-disk-0' failed - volume is busy")),
            ("MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne (null, true)", () => MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne(null, true)),
            ("MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne (TaskState.Running, true)", () => MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne(TaskState.Running, true)),
            ("MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne (TaskState.Ok, false)", () => MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne(TaskState.Ok, false)),
            ("MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne (TaskState.Error, false)", () => MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne(TaskState.Error, false)),
            ("Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt (ToolIds.Maintenance, Capabilities.NodesMaintenance)", () => Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt(ToolIds.Maintenance, Capabilities.NodesMaintenance)),
            ("Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt (ToolIds.Rebalance, Capabilities.Tools)", () => Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt(ToolIds.Rebalance, Capabilities.Tools)),
            ("Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt (ToolIds.DiskMove, Capabilities.Tools)", () => Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt(ToolIds.DiskMove, Capabilities.Tools)),
            ("Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt (ToolIds.Evacuate, Capabilities.Tools)", () => Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt(ToolIds.Evacuate, Capabilities.Tools)),
            ("NeedsConfirm_WhenRunning_ShouldBeTrue", NeedsConfirm_WhenRunning_ShouldBeTrue),
            ("NeedsConfirm_WhenWaiting_ShouldBeFalse", NeedsConfirm_WhenWaiting_ShouldBeFalse));

        void Decide_WhenTheStepIsPassable_ShouldFollowItsState()
        {
            var fautes = new List<string>();
            foreach (var (state, expected) in Decide_WhenTheStepIsPassable_ShouldFollowItsStateCases)
            {
                try { Check(state, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({state}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(JobState state, JobPassMode expected)
            {
                Assert.That(JobPassRules.Decide(state, true), Is.EqualTo(expected));
            }
        }

        void Decide_WhenTheStepIsNotPassable_ShouldOfferNothing(JobState state) =>
            Assert.That(JobPassRules.Decide(state, false), Is.EqualTo(JobPassMode.None));

        void TaskToStop_WhenTheHaRunsTheMigration_ShouldPreferTheRealMigration() =>
            Assert.That(JobPassRules.TaskToStop("UPID:hamigrate", "UPID:qmigrate"), Is.EqualTo("UPID:qmigrate"));

        void TaskToStop_WhenOnlyTheStepTaskExists_ShouldStopIt() =>
            Assert.That(JobPassRules.TaskToStop("UPID:qmigrate", null), Is.EqualTo("UPID:qmigrate"));

        void TaskToStop_WhenNoTaskWasLaunched_ShouldReturnNull(string? upid, string? progress) =>
            Assert.That(JobPassRules.TaskToStop(upid, progress), Is.Null);

        void CleanupSignalled_WhenProxmoxLogsItsAbortCleanup_ShouldBeTrue(string line) =>
            Assert.That(JobPassRules.CleanupSignalled(["starting migration", "ERROR: migration aborted", line]), Is.True);

        void CleanupSignalled_WhenALineOnlyMentionsRemoveOrFree_ShouldBeFalse(string line) =>
            Assert.That(JobPassRules.CleanupSignalled(["starting migration", line]), Is.False);

        void CleanupSignalled_WhenTheCleanupFailed_ShouldBeFalse(string line) =>
            Assert.That(JobPassRules.CleanupSignalled(["aborting phase 2 - cleanup resources", line]), Is.False);

        void MayStop_WhenTheTrackerKnowsTheTask_ShouldStopOnlyARunningOne(TaskState? known, bool expected) =>
            Assert.That(JobPassRules.MayStop(known), Is.EqualTo(expected));

        void Capability_WhenTheJobComesFromATool_ShouldBeTheFunctionThatLaunchedIt(string tool, string expected) =>
            Assert.That(JobPassRules.Capability(tool), Is.EqualTo(expected));

        void NeedsConfirm_WhenRunning_ShouldBeTrue() => Assert.That(JobPassRules.NeedsConfirm(JobState.Running), Is.True);

        void NeedsConfirm_WhenWaiting_ShouldBeFalse() => Assert.That(JobPassRules.NeedsConfirm(JobState.Pending), Is.False);
    }

    private static void WithCause_WhenPassedWhileItsQuestionWaits_ShouldKeepTheOriginalReason()
    {
        const string passed = "Passée par admin : vm-test-3 reste sur pve-demo3.";
        var asked = new JobManualActionDto { Instruction = "vm-test-3 ne part pas : migration aborted." };

        Assert.Multiple(() =>
        {
            Assert.That(JobPassRules.WithCause(passed, asked), Does.StartWith(passed).And.Contain("migration aborted"), "raison d'origine gardée");
            Assert.That(JobPassRules.WithCause(passed, asked with { Choice = "retry" }), Is.EqualTo(passed), "question déjà répondue : rien");
            Assert.That(JobPassRules.WithCause(passed, null), Is.EqualTo(passed), "sans question : rien");
        });
    }
}
