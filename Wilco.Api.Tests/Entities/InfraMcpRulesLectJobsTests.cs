using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of operations, tasks and jobs: one line per fact, cut lists, last lines of an output.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectJobsTests
{
    private static JobDto Job(int steps, JobState state = JobState.Running) =>
        new()
        {
            Id = "job-1",
            Tool = "evacuate",
            Title = "Évacuer pve1",
            DatacenterId = "dc1",
            DatacenterName = "Lyon",
            RequestedBy = "jules@example.com",
            OperationNumber = "26A-42",
            State = state,
            StartedAt = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero),
            Steps = [.. Enumerable.Range(0, steps).Select(i => new JobStepDto
            {
                Index = i,
                Label = $"Migrer VM {100 + i}",
                State = i == 0 ? JobState.Error : JobState.Ok,
                Message = "message",
                Upid = $"UPID:pve1:{i}"
            })],
            ResumeData = "secret-resume-data"
        };

    [Test]
    public void JobSheet_WhenTheJobHasStepsOverTheLimit_ShouldCutTheStepsAndNeverShowTheResumeData()
    {
        var text = InfraMcpRules.JobSheet(Job(5), 2);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("26A-42").And.Contain("Évacuer pve1").And.Contain("Migrer VM 100").And.Contain("Migrer VM 101").And.Not.Contain("Migrer VM 102"));
            Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 3)));
            Assert.That(text, Does.Not.Contain("secret-resume-data"));
        });
    }

    /// <summary>"Skip" on a VM, or on a manual action: never "OK" nor "1 done", in the lists and on the page of the job.</summary>
    [Test]
    public void JobLine_WhenAPersonSkippedEverything_ShouldSaySkippedAndNothingDone([Values] bool manual)
    {
        var step = new JobStepDto { Index = 0, Label = "Migrer VM 100", State = JobState.Skipped, StartedAt = DateTimeOffset.UnixEpoch, EndedAt = DateTimeOffset.UnixEpoch };
        var job = Job(0, JobState.Ok) with
        {
            Steps = [manual ? step with { Manual = new JobManualActionDto { Instruction = "x", Resolution = JobManualResolution.Skipped } } : step with { Passed = true }]
        };

        Assert.Multiple(() =>
        {
            foreach (var text in new[] { InfraMcpRules.JobLine(job), InfraMcpRules.JobLine(JobRules.Summary(job)), InfraMcpRules.JobSheet(job, 10) })
            {
                Assert.That(text, Does.Contain(Words.Labeled(Messages.Mcp_Prop_SkippedByPerson, "1")).And.Contain(Words.Labeled(Messages.Mcp_Prop_Done, "0")));
                Assert.That(text, Does.Contain("État : Passé").And.Not.Contain(Messages.Mcp_Val_JobState_Skipped).And.Not.Contain(Messages.Mcp_Val_JobState_Ok));
            }

            Assert.That(InfraMcpRules.JobSheet(job, 10), Does.Contain(Words.Labeled(Messages.Mcp_Prop_SkippedByPerson, Messages.Mcp_Lect_Yes)), "the step says it too");
        });
    }

    /// <summary>A step skipped by a person and one never started: two different words, for their subtasks too.</summary>
    [Test]
    public void JobSheet_WhenAStepWasSkippedAndAnotherNeverStarted_ShouldNotSayTheSame()
    {
        var job = Job(0, JobState.Cancelled) with
        {
            Phases = [.. Enumerable.Range(0, 2).Select(i => new JobPhaseDto { Index = i, Label = $"P{i}", Planned = true, State = JobState.Skipped })],
            Steps =
            [
                new JobStepDto { Index = 0, Label = "a", State = JobState.Skipped, Passed = true, Phase = 0 }, new JobStepDto { Index = 1, Label = "b", State = JobState.Skipped, Phase = 1 }
            ]
        };

        var states = InfraMcpRules.JobSheet(job, 10).Split(Environment.NewLine).Where(l => l.Contains("État : ", StringComparison.Ordinal))
            .Select(l => l.Split("État : ")[1].Split(" · ")[0]);

        Assert.That(states, Is.EqualTo(new[] { Messages.Mcp_Val_JobState_Cancelled, "Passé", "Non lancé", "Passé", "Non lancé" }), "the job, its subtasks, its steps");
    }

    [Test]
    public void JobList_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimitNewestFirst()
    {
        var older = Job(1) with { Id = "old", Title = "Ancien", StartedAt = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero) };
        var newer = Job(1) with { Id = "new", Title = "Récent" };

        var empty = InfraMcpRules.JobList([], 10);
        var cut = InfraMcpRules.JobList([older, newer], 1);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("Récent").And.Not.Contain("Ancien"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void JobWait_WhenTheJobWaitsForAPersonOrRunsOn_ShouldSayWhatIsLeft()
    {
        var finished = InfraMcpRules.JobWait(Job(1, JobState.Ok), 10, true, 30);
        var running = InfraMcpRules.JobWait(Job(1), 10, false, 30);
        var waiting = InfraMcpRules.JobWait(Job(1, JobState.Waiting), 10, true, 30);

        Assert.Multiple(() =>
        {
            Assert.That(finished, Does.Not.Contain(Messages.Mcp_L11_JobWaitsForPerson).And.Not.Contain("wait_job"));
            Assert.That(running, Does.Contain("wait_job").And.Contain("30"));
            Assert.That(waiting, Does.Contain(Messages.Mcp_L11_JobWaitsForPerson));
        });
    }

    [Test]
    public void JobOutput_WhenThereAreMoreLinesThanTheLimit_ShouldShowTheLastOnesWithoutSecrets()
    {
        var output = new JobStepOutputDto { Lines = ["a", "b", "c", "d token: Hunter2Secret"], Running = true };

        var text = InfraMcpRules.JobOutput(output, 2);
        var empty = InfraMcpRules.JobOutput(new JobStepOutputDto(), 2);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("c").And.Contain("d").And.Not.Contain(Environment.NewLine + "a" + Environment.NewLine).And.Not.Contain("Hunter2Secret"));
            Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_L11_Tail, 2, 4)));
            Assert.That(empty, Does.Contain(Messages.Mcp_List_Empty));
        });
    }

    [Test]
    public void TaskPage_WhenOlderTasksExist_ShouldGiveTheMarkerToCallAgain()
    {
        var empty = InfraMcpRules.TaskPage(new TaskPageDto(), 10);
        // Marker on an out-of-scope task → never its UPID; wilco action (empty type) → its title, not a double space.
        var mine = new TaskDto
        {
            Upid = "UPID:pve1:1:qmsnapshot:101", DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Type = "", Description = "Snapshot t7s1",
            TargetId = "101", State = TaskState.Ok, StartedAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero),
            EndedAt = new DateTimeOffset(2026, 11, 14, 10, 1, 0, TimeSpan.Zero)
        };
        var page = InfraMcpRules.TaskPage(new TaskPageDto { Tasks = [mine], Older = new TaskCursor(1, "UPID:pve1:9:cephcreatepool:hidden") }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(page, Does.Not.Contain("cephcreatepool").And.Contain("upid=UPID:pve1:1:qmsnapshot:101").And.Contain("Snapshot t7s1 101"));
        });
    }

    // Task seen with its UPID masked: the "older ones" marker gives back neither its node nor its account, but remains a marker that paginates.
    [Test]
    public void TaskPage_WhenTheMarkerTaskIsScrubbed_ShouldGiveAnOpaqueMarker()
    {
        var scrubbed = new TaskDto
        {
            Upid = "UPID:pve-node-09:00013616:040B174B:6ADC7B80:qmigrate:100:svc-api@pam!app:", UpidText = "UPID:un autre nœud:00013616:040B174B:6ADC7B80:qmigrate:100:-:",
            DatacenterId = "dc1", DatacenterName = "Labo", Node = "un autre nœud", Type = "qmigrate", TargetId = "100", State = TaskState.Ok,
            StartedAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero), EndedAt = new DateTimeOffset(2026, 11, 14, 10, 1, 0, TimeSpan.Zero)
        };
        var shown = new TaskPageDto { Tasks = [scrubbed], Older = TaskArchiveRules.CursorAfter(scrubbed) };

        var masked = InfraMcpRules.TaskPage(shown, 10, c => c with { Upid = "~opaque" });
        var plain = InfraMcpRules.TaskPage(shown with { Tasks = [scrubbed with { UpidText = null }] }, 10, c => c with { Upid = "~opaque" });

        Assert.Multiple(() =>
        {
            Assert.That(masked, Does.Not.Contain("pve-node-09").And.Not.Contain("svc-api").And.Not.Contain("!app"));
            Assert.That(masked, Does.Contain($"before={shown.Older!.Before}").And.Contain("upid=~opaque"));
            Assert.That(plain, Does.Contain("upid=UPID:pve-node-09:00013616").And.Not.Contain("~opaque"), "tâche non masquée : repère inchangé");
        });
    }

    // "Créer t8-vm t8-vm": the name is only added if the title does not carry it.
    [Test]
    public void Task_WhenTheTitleAlreadyNamesTheTarget_ShouldNotRepeatTheName()
    {
        TaskDto Of(string description, string name) => new()
        {
            Upid = "UPID:pve1:1:x:101", DatacenterId = "dc1", DatacenterName = "Labo", Node = "pve1", Type = "", Description = description, TargetId = "101", TargetName = name,
            State = TaskState.Ok, StartedAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero), EndedAt = new DateTimeOffset(2026, 11, 14, 10, 1, 0, TimeSpan.Zero)
        };

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.Task(Of("Créer t8-vm", "t8-vm")), Does.Contain("Créer t8-vm ·").And.Not.Contain("t8-vm t8-vm"));
            Assert.That(InfraMcpRules.Task(Of("Snapshot s1", "t8-vm")), Does.Contain("Snapshot s1 t8-vm ·"));
        });
    }

    [Test]
    public void GuestLife_WhenTheStoryHasEntries_ShouldListThemOldestFirstWithCreationAndDeletion()
    {
        var story = new GuestLifeStoryDto(
            [new GuestLifeEntryDto { At = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), Title = "Suppression" },
             new GuestLifeEntryDto { At = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), Title = "Création" }],
            new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero));

        var text = InfraMcpRules.GuestLife(story, 10);

        Assert.That(text.IndexOf("Création", StringComparison.Ordinal), Is.LessThan(text.LastIndexOf("Suppression", StringComparison.Ordinal)));
    }

    [Test]
    public void OperationSheet_WhenTheOperationHasAJobAndAuditLines_ShouldShowBoth()
    {
        var text = InfraMcpRules.OperationSheet(new OperationDto
        {
            Number = "26A-42",
            Job = Job(1),
            Entries = [new AuditEntryDto { Action = "VmStart", UserEmail = "jules@example.com", Success = true, EntityType = "VM", EntityName = "web1", OperationNumber = "26A-42" }]
        }, 10);

        Assert.That(text, Does.Contain("26A-42").And.Contain("Évacuer pve1").And.Contain("jules@example.com").And.Contain("web1"));
    }
}
