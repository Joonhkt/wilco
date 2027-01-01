using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClipboardTextTests
{
    private const string Upid = "UPID:pve-node-01:0000A1B2:0012C3D4:66F6E1A0:qmigrate:101:wilco@pve!wilco:";
    private static readonly DateTimeOffset _Started = new(2026, 10, 3, 8, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _Now = _Started.AddMinutes(5);

    private static TaskDto Task(string? description = "Migrer web-01", string? targetId = "101", string node = "pve-node-01", string? exitStatus = null,
        TaskState state = TaskState.Running) => new()
    {
        Upid = Upid,
        DatacenterId = "dc1",
        DatacenterName = "Paris DC1",
        Node = node,
        Type = "qmigrate",
        TargetId = targetId,
        Description = description,
        StartedAt = _Started,
        State = state,
        ExitStatus = exitStatus
    };

    private static TaskLogDto Log(TaskState state, string? exitStatus, params string[] lines) => new() { State = state, ExitStatus = exitStatus, Lines = lines };

    private static string Started => DisplayFormat.DateTime(_Started);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Job_WhenStepsHaveMessagesAndTasks_ShouldListThemNumberedWithTheirUpid", Job_WhenStepsHaveMessagesAndTasks_ShouldListThemNumberedWithTheirUpid),
            ("Job_WhenSplitInSubTasks_ShouldListEachSubTaskThenItsStepsAndTheManualCommand", Job_WhenSplitInSubTasks_ShouldListEachSubTaskThenItsStepsAndTheManualCommand),
            ("Job_WhenRunningWithoutFailureOrCorrelation_ShouldMeasureUntilNowAndOmitThem", Job_WhenRunningWithoutFailureOrCorrelation_ShouldMeasureUntilNowAndOmitThem),
            ("CephCheck_ShouldStartWithSeverityCodeAndMessageThenTheDetailLines", CephCheck_ShouldStartWithSeverityCodeAndMessageThenTheDetailLines),
            ("TaskHeader_WhenAValueSpansSeveralLines_ShouldKeepTheHeaderOnOneLine", TaskHeader_WhenAValueSpansSeveralLines_ShouldKeepTheHeaderOnOneLine),
            ("TaskStateText_ShouldMatchTheBadge", TaskStateText_ShouldMatchTheBadge),
            ("TaskLog_WhenTheLogIsEmpty_ShouldBeTheHeaderAlone", TaskLog_WhenTheLogIsEmpty_ShouldBeTheHeaderAlone),
            ("TaskHeader_WhenTheExitStatusRepeatsTheState_ShouldNotRepeatIt", TaskHeader_WhenTheExitStatusRepeatsTheState_ShouldNotRepeatIt),
            ("TaskLog_WhenTheLogHasCrLf_ShouldCopyItWithLfOnly", TaskLog_WhenTheLogHasCrLf_ShouldCopyItWithLfOnly),
            ("TaskLog_WhenAllFieldsArePresent_ShouldStartWithTheFullHeaderThenABlankLineThenTheLog", TaskLog_WhenAllFieldsArePresent_ShouldStartWithTheFullHeaderThenABlankLineThenTheLog),
            ("TaskHeader_WhenFieldsAreMissing_ShouldOmitThem", TaskHeader_WhenFieldsAreMissing_ShouldOmitThem),
            ("TaskHeader_WhenTheLogIsNewerThanTheTaskList_ShouldUseItsStateAndExitStatus", TaskHeader_WhenTheLogIsNewerThanTheTaskList_ShouldUseItsStateAndExitStatus),
            ("TaskHeader_WhenTheLogIsNotLoaded_ShouldUseTheTaskState", TaskHeader_WhenTheLogIsNotLoaded_ShouldUseTheTaskState),
            ("Lines_WhenLinesEndWithCrLfOrCr_ShouldUseLfOnlyWithoutDoublingLineBreaks", Lines_WhenLinesEndWithCrLfOrCr_ShouldUseLfOnlyWithoutDoublingLineBreaks));

        void Job_WhenStepsHaveMessagesAndTasks_ShouldListThemNumberedWithTheirUpid()
        {
            var job = new JobDto
            {
                Id = "job1",
                Tool = ToolIds.Evacuate,
                Title = "Vider pve-node-01",
                DatacenterId = "dc1",
                DatacenterName = "Paris DC1",
                RequestedBy = "alice@example.com",
                CorrelationId = "corr-42",
                StartedAt = _Started,
                EndedAt = _Started.AddMinutes(3).AddSeconds(5),
                State = JobState.Warning,
                Steps =
                [
                    new JobStepDto
                    {
                        Index = 0, Label = "Migrer web-01", State = JobState.Ok, Upid = Upid, Message = "Migrée vers pve-node-02", StartedAt = _Started,
                        EndedAt = _Started.AddSeconds(42)
                    },
                    new JobStepDto
                    {
                        Index = 1, Label = "Migrer db-01", State = JobState.Error, Message = "migration aborted\r\nVM locked", StartedAt = _Started.AddMinutes(1),
                        EndedAt = _Started.AddMinutes(2)
                    },
                    new JobStepDto { Index = 2, Label = "Migrer app-01", State = JobState.Skipped }
                ]
            };

            var text = ClipboardText.Job(job, "Vider un nœud", s => s.ToString(), s => s.State.ToString(), _Now);

            Assert.That(text, Is.EqualTo(
                "Vider pve-node-01\n" +
                $"Outil : Vider un nœud · Datacenter : Paris DC1 · Demandeur : alice@example.com · État : Warning · Début : {Started} · Durée : 3 min · Corrélation : corr-42\n" +
                "Étapes terminées : 2 / 3, dont 1 en échec\n" +
                "\n" +
                $"1. [Ok] Migrer web-01 · Début : {Started} · Durée : 42 s\n" +
                "   Migrée vers pve-node-02\n" +
                $"   {Upid}\n" +
                $"2. [Error] Migrer db-01 · Début : {DisplayFormat.DateTime(_Started.AddMinutes(1))} · Durée : 1 min\n" +
                "   migration aborted\n" +
                "   VM locked\n" +
                "3. [Skipped] Migrer app-01"));
        }

        void Job_WhenSplitInSubTasks_ShouldListEachSubTaskThenItsStepsAndTheManualCommand()
        {
            var job = new JobDto
            {
                Id = "job3",
                Tool = ToolIds.Maintenance,
                Title = "Maintenance de pve-node-03 : mettre à jour",
                DatacenterId = "dc1",
                DatacenterName = "Paris DC1",
                RequestedBy = "alice@example.com",
                StartedAt = _Started,
                State = JobState.Waiting,
                Phases =
                [
                    new JobPhaseDto { Index = 0, Label = "Vérifications", State = JobState.Ok, Planned = true },
                    new JobPhaseDto { Index = 1, Label = "Mettre à jour", State = JobState.Waiting, Planned = true, ContinuedBy = "admin@example.com" }
                ],
                Steps =
                [
                    new JobStepDto { Index = 0, Phase = 0, Label = "Quorum", State = JobState.Ok },
                    new JobStepDto
                    {
                        Index = 1, Phase = 1, Label = "Mettre à jour pve-node-03", State = JobState.Waiting, Message = "Mettez à jour le nœud",
                        Manual = new JobManualActionDto { Instruction = "Mettez à jour le nœud", Command = "apt update && apt full-upgrade" }
                    }
                ]
            };

            var text = ClipboardText.Job(job, "Maintenance d'un nœud", s => s.ToString(), s => s.State.ToString(), _Now);

            Assert.That(text, Does.EndWith(
                "\n\nSous-tâche 1 : Vérifications [Ok]\n" +
                "1. [Ok] Quorum\n" +
                "\n" +
                "Sous-tâche 2 : Mettre à jour [Waiting] · suite lancée malgré l'échec par admin@example.com\n" +
                "2. [Waiting] Mettre à jour pve-node-03\n" +
                "   Mettez à jour le nœud\n" +
                "   Action manuelle : apt update && apt full-upgrade"));
        }

        void Job_WhenRunningWithoutFailureOrCorrelation_ShouldMeasureUntilNowAndOmitThem()
        {
            var job = new JobDto
            {
                Id = "job2",
                Tool = ToolIds.Evacuate,
                Title = "Vider pve-node-01",
                DatacenterId = "dc1",
                DatacenterName = "Paris DC1",
                RequestedBy = "alice@example.com",
                StartedAt = _Started,
                State = JobState.Running,
                Steps = [new JobStepDto { Index = 0, Label = "Migrer web-01", State = JobState.Running, StartedAt = _Started.AddMinutes(4) }]
            };

            var text = ClipboardText.Job(job, "Vider un nœud", s => s.ToString(), s => s.State.ToString(), _Now);
            var skipped = job with { State = JobState.Ok, Steps = [new JobStepDto { Index = 0, Label = "Migrer web-01", State = JobState.Skipped, Passed = true }] };

            Assert.Multiple(() =>
            {
                Assert.That(ClipboardText.Job(skipped, "Vider un nœud", s => s.ToString(), s => s.State.ToString(), _Now), Does.Contain("Étapes terminées : 0 / 1\n"), "skipped by a person: not done");
                Assert.That(text, Does.Contain("Durée : 5 min"));
                Assert.That(text, Does.Not.Contain("Corrélation"));
                Assert.That(text, Does.Contain("Étapes terminées : 0 / 1\n"));
                Assert.That(text, Does.Not.Contain("en échec"));
                Assert.That(text, Does.EndWith("1. [Running] Migrer web-01 · Début : " + DisplayFormat.DateTime(_Started.AddMinutes(4)) + " · Durée : 1 min"));
            });
        }

        void CephCheck_ShouldStartWithSeverityCodeAndMessageThenTheDetailLines()
        {
            var check = new CephCheckDto
            {
                Code = "OSD_DOWN",
                Severity = "HEALTH_WARN",
                Message = "1 osds down",
                Details = ["osd.3 (root=default,host=pve-node-02) is down", "osd.3 last seen 120 s ago\r"]
            };

            Assert.That(ClipboardText.CephCheck(check), Is.EqualTo(
                "HEALTH_WARN OSD_DOWN : 1 osds down\nosd.3 (root=default,host=pve-node-02) is down\nosd.3 last seen 120 s ago"));
        }

        void TaskHeader_WhenAValueSpansSeveralLines_ShouldKeepTheHeaderOnOneLine()
        {
            var header = ClipboardText.TaskHeader(Task(description: "Migrer\r\nweb-01"), Log(TaskState.Error, "migration aborted\n  (duration 00:00:02)\r\n"));

            Assert.Multiple(() =>
            {
                Assert.That(header, Does.Not.Contain("\n"));
                Assert.That(header, Does.Not.Contain("\r"));
                Assert.That(header, Does.StartWith("Migrer web-01 · "));
                Assert.That(header, Does.Contain("Statut : Erreur (migration aborted (duration 00:00:02))"));
            });
        }

        void TaskStateText_ShouldMatchTheBadge()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClipboardText.TaskStateText(TaskState.Running), Is.EqualTo("En cours"));
                Assert.That(ClipboardText.TaskStateText(TaskState.Ok), Is.EqualTo("OK"));
                Assert.That(ClipboardText.TaskStateText(TaskState.Warning), Is.EqualTo("Avertissements"));
                Assert.That(ClipboardText.TaskStateText(TaskState.Error), Is.EqualTo("Erreur"));
            });
        }

        void TaskLog_WhenTheLogIsEmpty_ShouldBeTheHeaderAlone()
        {
            var header = ClipboardText.TaskHeader(Task(), Log(TaskState.Running, null));

            Assert.Multiple(() =>
            {
                Assert.That(ClipboardText.TaskLog(Task(), Log(TaskState.Running, null)), Is.EqualTo(header));
                Assert.That(ClipboardText.TaskLog(Task(), Log(TaskState.Running, null, "")), Is.EqualTo(header), "une ligne vide seule");
                Assert.That(ClipboardText.TaskLog(Task(), null), Is.EqualTo(ClipboardText.TaskHeader(Task(), null)), "journal pas encore lu");
            });
        }

        void TaskHeader_WhenTheExitStatusRepeatsTheState_ShouldNotRepeatIt()
        {
            var header = ClipboardText.TaskHeader(Task(), Log(TaskState.Ok, "OK"));

            Assert.Multiple(() =>
            {
                Assert.That(header, Does.Contain("Statut : OK ·"));
                Assert.That(header, Does.Not.Contain("OK (OK)"));
            });
        }

        void TaskLog_WhenTheLogHasCrLf_ShouldCopyItWithLfOnly()
        {
            var text = ClipboardText.TaskLog(Task(), Log(TaskState.Ok, "OK", "line 1\r", "line 2\r"));

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.EndWith("\n\nline 1\nline 2"));
                Assert.That(text, Does.Not.Contain("\r"));
            });
        }

        void TaskLog_WhenAllFieldsArePresent_ShouldStartWithTheFullHeaderThenABlankLineThenTheLog()
        {
            var text = ClipboardText.TaskLog(Task(), Log(TaskState.Error, "migration aborted", "starting migration of VM 101", "ERROR: migration aborted"));

            Assert.That(text, Is.EqualTo(
                $"Migrer web-01 · Type : qmigrate · Cible : 101 · Datacenter : Paris DC1 · Nœud : pve-node-01 · Statut : Erreur (migration aborted) · Début : {Started} · {Upid}\n" +
                "\n" +
                "starting migration of VM 101\n" +
                "ERROR: migration aborted"));
        }

        void TaskHeader_WhenFieldsAreMissing_ShouldOmitThem()
        {
            var task = Task(description: null, targetId: null, node: "") with { Type = "", StartedAt = default };

            Assert.That(ClipboardText.TaskHeader(task, null), Is.EqualTo($"Datacenter : Paris DC1 · Statut : En cours · {Upid}"));
        }

        void TaskHeader_WhenTheLogIsNewerThanTheTaskList_ShouldUseItsStateAndExitStatus()
        {
            var header = ClipboardText.TaskHeader(Task(state: TaskState.Running), Log(TaskState.Warning, "WARNINGS: 2"));

            Assert.That(header, Does.Contain("Statut : Avertissements (WARNINGS: 2)"));
        }

        void TaskHeader_WhenTheLogIsNotLoaded_ShouldUseTheTaskState()
        {
            var header = ClipboardText.TaskHeader(Task(state: TaskState.Error, exitStatus: "command 'qm start 101' failed"), null);

            Assert.That(header, Does.Contain("Statut : Erreur (command 'qm start 101' failed)"));
        }

        void Lines_WhenLinesEndWithCrLfOrCr_ShouldUseLfOnlyWithoutDoublingLineBreaks()
        {
            var text = ClipboardText.Lines(["first\r", "second\r\nthird", "fourth\rfifth", "", null, "TASK OK\n"]);

            Assert.That(text, Is.EqualTo("first\nsecond\nthird\nfourth\nfifth\n\n\nTASK OK"));
        }
    }
}
