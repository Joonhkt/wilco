using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Job that follows a client's Semaphore task: title like My actions, outcome of the step after the end of the task.</summary>
[TestFixture]
public sealed class ClientRunJobTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage (SemaphoreTaskStatus.Success, "fini", JobState.Ok, null)""", () => Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage(SemaphoreTaskStatus.Success, "fini", JobState.Ok, null)),
            ("""Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage (SemaphoreTaskStatus.Stopped, null, JobState.Warning, "Arrêtée")""", () => Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage(SemaphoreTaskStatus.Stopped, null, JobState.Warning, "Arrêtée")),
            ("""Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage (SemaphoreTaskStatus.Error, " Unknown thread id: 99999 ", JobState.Error, "Unknown thread id: 99999")""", () => Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage(SemaphoreTaskStatus.Error, " Unknown thread id: 99999 ", JobState.Error, "Unknown thread id: 99999")),
            ("""Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage (SemaphoreTaskStatus.Unknown, "Tâche Semaphore 12 introuvable : 404", JobState.Error, "Tâche Semaphore 12 introuvable : 404")""", () => Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage(SemaphoreTaskStatus.Unknown, "Tâche Semaphore 12 introuvable : 404", JobState.Error, "Tâche Semaphore 12 introuvable : 404")),
            ("Title_ShouldJoinTheOperationAndTheClient", Title_ShouldJoinTheOperationAndTheClient),
            ("Outcome_WhenTheTaskFailsWithoutMessage_ShouldSayItsStatus", Outcome_WhenTheTaskFailsWithoutMessage_ShouldSayItsStatus),
            ("""Code_ShouldBeTheCodeOfTheLaunch (ClientRunKind.Operation, "5152")""", () => Code_ShouldBeTheCodeOfTheLaunch(ClientRunKind.Operation, "5152")),
            ("""Code_ShouldBeTheCodeOfTheLaunch (ClientRunKind.Action, "5152")""", () => Code_ShouldBeTheCodeOfTheLaunch(ClientRunKind.Action, "5152")),
            ("""Code_ShouldBeTheCodeOfTheLaunch (ClientRunKind.Deploy, "5188")""", () => Code_ShouldBeTheCodeOfTheLaunch(ClientRunKind.Deploy, "5188")),
            ("""Code_ShouldBeTheCodeOfTheLaunch (ClientRunKind.Destroy, "5173")""", () => Code_ShouldBeTheCodeOfTheLaunch(ClientRunKind.Destroy, "5173")));

        void Outcome_WhenTheTaskEnds_ShouldGiveTheStepStateAndSemaphoresMessage(SemaphoreTaskStatus status, string? message, JobState state,
        string? expected)
        {
            var (actualState, actualMessage) = ClientRunJob.Outcome(status, message);

            Assert.Multiple(() =>
            {
                Assert.That(actualState, Is.EqualTo(state));
                Assert.That(actualMessage, expected is null ? Is.Null : Does.StartWith(expected));
            });
        }

        void Title_ShouldJoinTheOperationAndTheClient() =>
            Assert.That(ClientRunJob.Title("Relance des services", "Citadelle Assurances"), Is.EqualTo("Relance des services · Citadelle Assurances"));

        void Outcome_WhenTheTaskFailsWithoutMessage_ShouldSayItsStatus() =>
            Assert.That(ClientRunJob.Outcome(SemaphoreTaskStatus.Error, null).Message, Is.EqualTo(ConnectorText.TaskStatus(SemaphoreTaskStatus.Error)));

        void Code_ShouldBeTheCodeOfTheLaunch(ClientRunKind kind, string expected) =>
            Assert.That(OperationCodes.ForClientRun(kind).ToString(), Is.EqualTo(expected));
    }
}
