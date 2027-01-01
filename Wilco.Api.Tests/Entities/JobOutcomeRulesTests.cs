using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>What a finished job, its steps and its audit say: never more than what was really done.</summary>
[TestFixture]
public sealed class JobOutcomeRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);

    private static JobStepDto Step(int index, JobState state, bool started = true, int phase = 0) =>
        new() { Index = index, Phase = phase, Label = $"web-{index}", State = state, StartedAt = started ? _Now : null, EndedAt = started ? _Now.AddMinutes(1) : null };

    private static JobDto Job(JobState state, params JobStepDto[] steps) => new()
    {
        Id = "job-1", Tool = ToolIds.Migration, Title = "Migrer", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@x", StartedAt = _Now,
        EndedAt = _Now.AddMinutes(5), State = state, Steps = steps
    };

    /// <summary>Finished job of two subtasks: the first one done, the second one skipped.</summary>
    private static JobDto Phased(JobState state, params JobStepDto[] steps) => Job(state, steps) with
    {
        Phases = [.. new[] { JobState.Ok, JobState.Skipped }.Select((s, i) => new JobPhaseDto { Index = i, Label = $"P{i}", Planned = true, State = s })]
    };

    private static JobManualActionDto Answered(JobManualResolution resolution, bool gate = false) => new() { Instruction = "x", Resolution = resolution, Gate = gate };

    private static IEnumerable<TestCaseData> Counts()
    {
        yield return new TestCaseData(Job(JobState.Cancelled, [.. Enumerable.Range(0, 14).Select(i => Step(i, JobState.Ok)), Step(14, JobState.Skipped, started: false)]), 14, 15, "1 non lancée");
        yield return new TestCaseData(Job(JobState.Warning, Step(0, JobState.Ok), Step(1, JobState.Error)), 1, 2, "1 en échec");
        yield return new TestCaseData(Job(JobState.Cancelled, Step(0, JobState.Ok), Step(1, JobState.Cancelled)), 1, 2, "1 interrompue");
        yield return new TestCaseData(Job(JobState.Ok, Step(0, JobState.Ok), Step(1, JobState.Skipped) with { Manual = Answered(JobManualResolution.Skipped) }), 1, 2, "1 passée");
        yield return new TestCaseData(Job(JobState.Ok, Step(0, JobState.Skipped) with { Passed = true }), 0, 1, "1 passée");
        yield return new TestCaseData(Job(JobState.Cancelled, Step(0, JobState.Ok), Step(1, JobState.Cancelled) with { Manual = Answered(JobManualResolution.Done, gate: true) }), 1, 2, "1 non lancée");
        // Subtasks: the one that was waiting was cut, the failed one is not done.
        var phases = Job(JobState.Cancelled, Step(0, JobState.Ok), Step(1, JobState.Cancelled, phase: 1), Step(2, JobState.Error, phase: 2)) with
        {
            Phases = [.. new[] { JobState.Ok, JobState.Cancelled, JobState.Error }.Select((s, i) => new JobPhaseDto { Index = i, Label = $"P{i}", Planned = true, State = s })]
        };
        yield return new TestCaseData(phases, 1, 3, "1 en échec · 1 interrompue");
        // Subtask skipped by a person: counted once; the one that still had a step to start stays "not started".
        var passed = Step(1, JobState.Skipped, phase: 1) with { Passed = true };
        yield return new TestCaseData(Phased(JobState.Ok, Step(0, JobState.Ok), passed), 1, 2, "1 passée");
        yield return new TestCaseData(Phased(JobState.Cancelled, Step(0, JobState.Ok), passed, Step(2, JobState.Skipped, started: false, phase: 1)), 1, 2, "1 non lancée · 1 passée");
    }

    [TestCaseSource(nameof(Counts))]
    public void Progress_WhenTheJobIsFinished_ShouldAddUpWithItsOutcome(JobDto job, int done, int total, string outcome) =>
        Assert.Multiple(() =>
        {
            Assert.That(JobPhases.Progress(job), Is.EqualTo((done, total)));
            Assert.That(JobRules.StepsOutcome(job), Is.EqualTo(outcome));
            Assert.That(JobRules.StepsOutcome(JobRules.Summary(job)), Is.EqualTo(outcome), "the list says the same");
        });

    /// <summary>Nothing succeeded and a person skipped a step: "Skipped", without becoming a failure; one step done is enough to stay a success.</summary>
    [Test]
    public void OnlyPassed_WhenNothingSucceeded_ShouldSaySkippedAndNeverFailed()
    {
        var passed = Step(0, JobState.Skipped) with { Passed = true };
        var alone = Job(JobState.Ok, passed) with { Tool = ToolIds.Maintenance };
        var mixed = Job(JobState.Ok, passed, Step(1, JobState.Ok)) with { Tool = ToolIds.Maintenance };

        Assert.Multiple(() =>
        {
            Assert.That(JobRules.OnlyPassed(alone), Is.True);
            Assert.That(JobRules.Summary(alone).OnlyPassed, Is.True, "the list says the same");
            Assert.That(JobRules.MaintenanceNotice(alone), Is.EqualTo("Migrer : passée"));
            Assert.That((alone.State, alone.Failed), Is.EqualTo((JobState.Ok, 0)), "not a failure for what follows");
            Assert.That(JobRules.OnlyPassed(mixed), Is.False);
            Assert.That(JobRules.MaintenanceNotice(mixed), Is.EqualTo("Migrer : terminée"));
            Assert.That(JobRules.OnlyPassed(Job(JobState.Cancelled, passed)), Is.False, "stopped on request");
            Assert.That(JobRules.OnlyPassed(Job(JobState.Ok, Step(0, JobState.Skipped, started: false))), Is.False, "never started");
        });
    }

    /// <summary>The word of Tasks and of the planner, also when the entry is written as not successful (a step failed, or a restart cut the job).</summary>
    [TestCase("OK", true, AuditEntryStatus.Ok)]
    [TestCase("passée", true, AuditEntryStatus.Passed)]
    [TestCase("interrompu à la demande", true, AuditEntryStatus.Interrupted)]
    [TestCase("interrompu à la demande", false, AuditEntryStatus.Interrupted)]
    [TestCase("interrompu par le redémarrage de l'API", false, AuditEntryStatus.Interrupted)]
    [TestCase("avec avertissements", true, AuditEntryStatus.Warning)]
    [TestCase("échecs partiels", false, AuditEntryStatus.Warning)]
    [TestCase("en erreur", false, AuditEntryStatus.Error)]
    public void Status_WhenAJobEnded_ShouldFollowItsEndAndNotOnlyItsFailures(string end, bool success, AuditEntryStatus expected)
    {
        var entry = new AuditEntryDto
        {
            Id = 1, Timestamp = _Now, UserEmail = "alice@x", Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, EntityId = "job-1", Success = success,
            Details = $"Migrer : fin du job, {end} (1/2 étape(s), 0 en échec)"
        };

        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.Status(entry), Is.EqualTo(expected));
            Assert.That(ClipboardText.AuditStatus(entry), Is.EqualTo(AuditDisplay.StatusLabel(expected)), "the copied line says the same");
        });
    }

    /// <summary>End of a step in a running job: the same status on the page, in the CSV and for an AI agent.</summary>
    [TestCase(nameof(Messages.AuditText_JobState_Passed), AuditEntryStatus.Passed)]
    [TestCase(nameof(Messages.AuditText_JobState_Ok), AuditEntryStatus.Ok)]
    public void Status_WhenAStepEnded_ShouldOnlySaySkippedWhenAPersonSkippedIt(string end, AuditEntryStatus expected)
    {
        var detail = AuditDetail.Of(nameof(Messages.AuditText_Colon), "maintenance", AuditDetail.Of(nameof(Messages.AuditText_Step_End), "Préparer", "Maintenance HA", AuditDetail.Of(end)));
        var entry = new AuditEntryDto
        {
            Id = 1, Timestamp = _Now, UserEmail = "alice@x", Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, EntityId = "job-1", Success = true,
            Details = detail.ToString(), DetailParts = detail.ToJson()
        };

        Assert.Multiple(() =>
        {
            Assert.That(AuditDisplay.Status(entry), Is.EqualTo(expected));
            Assert.That(AuditCsv.Build([entry]), Does.Contain($";{AuditDisplay.StatusLabel(expected)};"));
            Assert.That(InfraMcpRules.AuditLine(entry).Contains("Passée", StringComparison.Ordinal), Is.EqualTo(expected == AuditEntryStatus.Passed));
        });
    }

    [Test]
    public void StepLog_WhenAPersonSkippedTheStepWhileItRan_ShouldNotSayItNeverStarted()
    {
        string End(JobStepDto step) => JobJournal.OfStep(step with { EndedAt = _Now.AddMinutes(1) }, [], [], labelled: false)[^1].Text;

        Assert.Multiple(() =>
        {
            Assert.That(End(Step(0, JobState.Skipped) with { Passed = true }), Is.EqualTo("Étape terminée : passée."));
            Assert.That(End(Step(0, JobState.Skipped, started: false)), Is.EqualTo("Étape terminée : non lancée."));
        });
    }

    [Test]
    public void Combine_WhenEveryServerSkippedAStep_ShouldNotSayItWasDone() => Assert.Multiple(() =>
    {
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Skipped, JobState.Skipped], true), Is.EqualTo(JobState.Skipped));
        Assert.That(MaintenanceChosenSteps.Combine([JobState.Ok, JobState.Skipped], true), Is.EqualTo(JobState.Ok));
    });

    [Test]
    public void PreviousRun_WhenAnotherScheduleDoesTheSame_ShouldNotPointToIt()
    {
        var job = Job(JobState.Ok, Step(0, JobState.Ok)) with { Tool = ToolIds.ActionPlanner, Title = "Nuit" };
        var same = JobRules.Summary(job with { Id = "same", StartedAt = _Now.AddDays(-2) });
        var other = JobRules.Summary(job with { Id = "other", Title = "Week-end", StartedAt = _Now.AddDays(-1) });

        Assert.Multiple(() =>
        {
            Assert.That(JobRules.PreviousRun(job, [other, same])?.Id, Is.EqualTo("same"));
            Assert.That(JobRules.PreviousRun(job, [other]), Is.Null);
        });
    }

    /// <summary>The title of the schedule (language of its author) and that of its job (language of the installation, elision) may differ.</summary>
    [Test]
    public void MaintenanceJobs_WhenTheTitlesDiffer_ShouldFindEachJobByItsNodeAndItsTime()
    {
        ScheduledMaintenanceDto Schedule(int id, string node, int minutes) =>
            new() { Id = id, DatacenterId = "dc1", Node = node, Title = $"Maintenance of {node}", RunAt = _Now.AddMinutes(minutes), State = ScheduledMaintenanceState.Done };

        var found = ActionScheduleRules.MaintenanceJobs(
            [Schedule(1, "alpha1", 0), Schedule(2, "alpha1", 30), Schedule(3, "alpha10", 0), Schedule(4, "alpha2", 0), Schedule(5, "alpha3", 0)],
            [
                ("second", "dc1", "Maintenance d'alpha1", _Now.AddMinutes(31)), ("first", "dc1", "Maintenance d'alpha1", _Now.AddMinutes(1)),
                ("elsewhere", "dc2", "Maintenance d'alpha2", _Now.AddMinutes(1)), ("later", "dc1", "Maintenance d'alpha3", _Now.AddHours(3))
            ], TimeSpan.FromHours(2));

        Assert.That(found, Is.EquivalentTo(new Dictionary<int, string> { [1] = "first", [2] = "second" }));
    }

    /// <summary>Late, then refused and tried again until the end of its tries: still found, even when that lasts longer than the planned hours.</summary>
    [TestCase(2, 30, 60, 5, 120)]
    [TestCase(2, 30, 180, 5, 215)]
    public void MaintenanceWindow_WhenTheTriesLastLongerThanThePlannedHours_ShouldCoverThem(int hours, int late, int retry, int every, int expected) =>
        Assert.That(ActionScheduleRules.MaintenanceWindow(hours, late, retry, every), Is.EqualTo(TimeSpan.FromMinutes(expected)));

    [Test]
    public void PassageState_WhenItsJobIsNoLongerKept_ShouldNotBeRunning() =>
        Assert.That(ActionScheduleRules.PassageState(new ActionAgendaItemDto { Outcome = ActionRunOutcome.Started }), Is.EqualTo(ActionPassageState.Started));

    /// <summary>A VM uses less on its node than the RAM it may need elsewhere: the nodes shown follow the same figures as the plan.</summary>
    [Test]
    public void Apply_WhenAVmFreesLessThanItTakes_ShouldGiveTheFiguresOfThePlan()
    {
        const long gib = 1L << 30;
        PlacementNode[] nodes = [new("n1", true, 90 * gib, 100 * gib), new("n2", true, 20 * gib, 100 * gib)];
        var vm = new EvacuationCandidate(1, true, 16 * gib, 32 * gib, null, new Dictionary<string, IReadOnlyList<string>>(), []);

        var plan = RebalancePlanner.Plan(nodes, [new RebalanceCandidate(vm, "n1")], 10);
        var shown = RebalanceProjection.Apply([.. plan.Before.Keys.Select(n => new NodeProjectionDto(n, plan.Before[n], plan.After[n], 100 * gib))],
            [.. plan.Moves.Select(m => new ToolMoveDto(m.VmId, "web", m.From, m.To, m.Mem, m.Freed))]);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Moves.Single().Freed, Is.LessThan(plan.Moves.Single().Mem));
            foreach (var node in shown)
                Assert.That(node.RamAfter, Is.EqualTo(plan.After[node.Node]).Within(1e-9), node.Node);
        });
    }

    [Test]
    public void WaitsForGuests_ShouldOnlyExcuseTheSchedulerWhileTheNodeStartsItsVms()
    {
        var scheduler = new NodeServiceDto { Name = "pvescheduler", State = "dead", ActiveState = "inactive" };
        PveTaskListItem[] starting = [new() { Type = "startall" }];

        Assert.Multiple(() =>
        {
            Assert.That(HealthService.WaitsForGuests(scheduler, starting), Is.True);
            Assert.That(HealthService.WaitsForGuests(scheduler, [new() { Type = "startall", EndTime = 5 }]), Is.False, "VMs started, still stopped");
            Assert.That(HealthService.WaitsForGuests(scheduler with { ActiveState = "failed" }, starting), Is.False);
            Assert.That(HealthService.WaitsForGuests(scheduler with { Name = "pveproxy" }, starting), Is.False);
        });
    }
}
