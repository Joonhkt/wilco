using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Task whose node goes down during the follow-up: nature of the failure, rest of the follow-up, proposed retry.</summary>
[TestFixture]
public sealed class TaskNodeWaitRulesTests
{
    private static readonly DateTimeOffset _Since = new(2026, 10, 23, 8, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CanRetry_ShouldOfferItOnceTheJobEndedOrWhileItsPhaseAwaitsADecision", CanRetry_ShouldOfferItOnceTheJobEndedOrWhileItsPhaseAwaitsADecision),
            ("Decide_WhenTheNodeIsMute_ShouldWaitUntilTheDeadlineThenGiveUp", Decide_WhenTheNodeIsMute_ShouldWaitUntilTheDeadlineThenGiveUp),
            ("Decide_WhenTheTaskIsMissingOrTheErrorIsOther_ShouldGiveUpAtOnceOrAtTheThreshold", Decide_WhenTheTaskIsMissingOrTheErrorIsOther_ShouldGiveUpAtOnceOrAtTheThreshold),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (true, null, "Proxmox « Paris » ne répond pas", null, TaskReadFailure.NodeUnreachable)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(true, null, "Proxmox « Paris » ne répond pas", null, TaskReadFailure.NodeUnreachable)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, 595, "Connection refused (node 'pve-node-03' is offline)", null, TaskReadFailure.NodeUnreachable)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, 595, "Connection refused (node 'pve-node-03' is offline)", null, TaskReadFailure.NodeUnreachable)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, 596, "Connection timed out", null, TaskReadFailure.NodeUnreachable)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, 596, "Connection timed out", null, TaskReadFailure.NodeUnreachable)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, 400, "Parameter verification failed.", "{\"errors\":{\"upid\":\"no such task\"}}", TaskReadFailure.TaskMissing)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, 400, "Parameter verification failed.", "{\"errors\":{\"upid\":\"no such task\"}}", TaskReadFailure.TaskMissing)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, 500, "no such task 'UPID:pve1:…'", null, TaskReadFailure.TaskMissing)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, 500, "no such task 'UPID:pve1:…'", null, TaskReadFailure.TaskMissing)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, 403, "Permission check failed", null, TaskReadFailure.Other)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, 403, "Permission check failed", null, TaskReadFailure.Other)),
            ("""Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther (false, null, "réponse inattendue", null, TaskReadFailure.Other)""", () => Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(false, null, "réponse inattendue", null, TaskReadFailure.Other)),
            ("""DiedWithNode_ShouldSpotATaskCutOffByItsNode (TaskState.Error, "unexpected status", true)""", () => DiedWithNode_ShouldSpotATaskCutOffByItsNode(TaskState.Error, "unexpected status", true)),
            ("""DiedWithNode_ShouldSpotATaskCutOffByItsNode (TaskState.Error, "VM 100 not running", false)""", () => DiedWithNode_ShouldSpotATaskCutOffByItsNode(TaskState.Error, "VM 100 not running", false)),
            ("""DiedWithNode_ShouldSpotATaskCutOffByItsNode (TaskState.Ok, "OK", false)""", () => DiedWithNode_ShouldSpotATaskCutOffByItsNode(TaskState.Ok, "OK", false)));

        void CanRetry_ShouldOfferItOnceTheJobEndedOrWhileItsPhaseAwaitsADecision()
        {
            var lost = new JobStepDto { Index = 0, Label = "web-01", State = JobState.Error, CanRetry = true, Phase = 0 };
            var plain = lost with { CanRetry = false };

            Assert.Multiple(() =>
            {
                Assert.That(TaskNodeWaitRules.CanRetry(Job(JobState.Warning, awaiting: false), lost), Is.True, "job terminé");
                Assert.That(TaskNodeWaitRules.CanRetry(Job(JobState.Waiting, awaiting: true), lost), Is.True, "suite suspendue sur sa sous-tâche");
                Assert.That(TaskNodeWaitRules.CanRetry(Job(JobState.Running, awaiting: false), lost), Is.False, "job encore en cours");
                Assert.That(TaskNodeWaitRules.CanRetry(Job(JobState.Warning, awaiting: false), plain), Is.False, "échec ordinaire : pas de relance");
                Assert.That(TaskNodeWaitRules.CanRetry(Job(JobState.Warning, awaiting: false), lost with { State = JobState.Ok }), Is.False);
            });
        }

        void Decide_WhenTheNodeIsMute_ShouldWaitUntilTheDeadlineThenGiveUp()
        {
            var max = TimeSpan.FromMinutes(240);

            Assert.Multiple(() =>
            {
                Assert.That(Decide(TaskReadFailure.NodeUnreachable, 1, _Since, max), Is.EqualTo(TaskFollowUpAction.WaitNode), "dès le premier échec, en jaune");
                Assert.That(Decide(TaskReadFailure.NodeUnreachable, 5000, _Since + TimeSpan.FromMinutes(239), max), Is.EqualTo(TaskFollowUpAction.WaitNode),
                    "le seuil des échecs ne compte pas pour un nœud muet");
                Assert.That(Decide(TaskReadFailure.NodeUnreachable, 2, _Since + max, max), Is.EqualTo(TaskFollowUpAction.Lost), "échéance passée");
            });
        }

        void Decide_WhenTheTaskIsMissingOrTheErrorIsOther_ShouldGiveUpAtOnceOrAtTheThreshold()
        {
            var max = TimeSpan.FromMinutes(240);

            Assert.Multiple(() =>
            {
                Assert.That(Decide(TaskReadFailure.TaskMissing, 1, _Since, max), Is.EqualTo(TaskFollowUpAction.Missing));
                Assert.That(Decide(TaskReadFailure.Other, 2, _Since, max), Is.EqualTo(TaskFollowUpAction.KeepTrying));
                Assert.That(Decide(TaskReadFailure.Other, 3, _Since, max), Is.EqualTo(TaskFollowUpAction.Lost));
            });
        }

        void Classify_WhenReadingFails_ShouldTellNodeFromTaskFromOther(bool unreachable, int? status, string message, string? details, TaskReadFailure expected) =>
            Assert.That(TaskNodeWaitRules.Classify(unreachable, status, message, details), Is.EqualTo(expected));

        void DiedWithNode_ShouldSpotATaskCutOffByItsNode(TaskState state, string exitStatus, bool expected) =>
            Assert.That(TaskNodeWaitRules.DiedWithNode(state, exitStatus), Is.EqualTo(expected));
    }

    private static TaskFollowUpAction Decide(TaskReadFailure failure, int failures, DateTimeOffset now, TimeSpan max) =>
        TaskNodeWaitRules.Decide(failure, failures, 3, _Since, now, max);

    private static JobDto Job(JobState state, bool awaiting) => new()
    {
        Id = "j1", Tool = "maintenance", Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Since, State = state,
        Phases = awaiting ? [new JobPhaseDto { Index = 0, Label = "Évacuer", AwaitingDecision = true, Planned = true }] : []
    };
}
