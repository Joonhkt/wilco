using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Overall bar of a maintenance: a VM move weighs one share per VM, the progress of the current subtask.</summary>
[TestFixture]
public sealed class JobWeightsTests
{
    private const string Migration = "UPID:pve1:0000A1B2:00C3D4E5:6720F0A0:qmigrate:101:root@pam:";

    [Test]
    public void Of_WhenA12VmEvacuationAndFiveOtherPhases_ShouldGiveTheEvacuation12Of17()
    {
        var job = Maintenance(JobState.Running, [
            Phase(0, JobState.Ok), Phase(1, JobState.Ok), Phase(2, JobState.Ok) with { GuestMoves = 12 },
            Phase(3, JobState.Running), Phase(4, JobState.Pending), Phase(5, JobState.Pending)
        ], Steps(2, 12, JobState.Ok));

        Assert.That(JobWeights.Of(job), Is.EqualTo(new[] { 1, 1, 12, 1, 1, 1 }));
        Assert.That(JobWeights.Share(job, p => p.Index == 2), Is.EqualTo(12 / 17.0).Within(1e-9));
        Assert.That(JobProgress.Overall(job), Is.EqualTo(14 / 17.0).Within(1e-9), "Vérifier, Préparer et les 12 VM faites");
        Assert.That(JobProgress.Percent(job), Is.EqualTo(82));
    }

    [Test]
    public void Of_WhenTheStepsAreNotKnownYet_ShouldUseThePlanThenTheLastMoveOfTheGroupThenOne()
    {
        var job = Maintenance(JobState.Running, [
            Phase(0, JobState.Pending) with { GuestMoves = 8 },
            Phase(1, JobState.Ok) with { GuestMoves = 0, Group = "pve1" },
            Phase(2, JobState.Pending) with { GuestMoves = 0, Group = "pve1" },
            Phase(3, JobState.Pending) with { GuestMoves = 0, Group = "pve2" },
            Phase(4, JobState.Pending)
        ], Steps(1, 5, JobState.Ok));

        Assert.That(JobWeights.Of(job), Is.EqualTo(new[] { 8, 5, 5, 1, 1 }), "aperçu, étapes, retour = l'évacuation du serveur, inconnu = 1, autre = 1");
    }

    [Test]
    public void Moves_WhenAStepLaunchedAMigration_ShouldWeighPerVmEvenWithoutTheMark()
    {
        var steps = Steps(0, 3, JobState.Ok).Select((s, i) => i == 0 ? s with { Upid = Migration } : s).ToList();
        var job = Maintenance(JobState.Ok, [Phase(0, JobState.Ok), Phase(1, JobState.Ok)], [.. steps.Select(s => s with { Phase = 1 })]);

        Assert.That(JobWeights.Of(job), Is.EqualTo(new[] { 1, 3 }), "job relu en base : la migration dit que la sous-tâche déplace des VM");
        Assert.That(JobWeights.Moves(Phase(0, JobState.Ok), Steps(0, 2, JobState.Ok)), Is.False);
    }

    [Test]
    public void Overall_WhenTheEvacuationWeightIsLearntAtItsStart_ShouldNeverGoBackWithTheFloorNorReach100()
    {
        var before = Maintenance(JobState.Running, [Phase(0, JobState.Ok), Phase(1, JobState.Pending) with { GuestMoves = 0 }, Phase(2, JobState.Pending)], []);
        var after = before with { Phases = [Phase(0, JobState.Ok), Phase(1, JobState.Running) with { GuestMoves = 0 }, Phase(2, JobState.Pending)], Steps = Steps(1, 12, JobState.Pending) };
        var peak = JobProgress.Monotone(JobProgress.Overall(before), 0, false);

        Assert.That(peak, Is.EqualTo(1 / 3.0).Within(1e-9));
        Assert.That(JobProgress.Overall(after), Is.EqualTo(1 / 14.0).Within(1e-9), "les 12 VM connues pèsent 12 parts");
        Assert.That(JobProgress.Monotone(JobProgress.Overall(after), peak, false), Is.EqualTo(peak), "le plancher garde le plus haut déjà vu");
        var nearEnd = after with { Phases = [Phase(0, JobState.Ok), Phase(1, JobState.Ok) with { GuestMoves = 0 }, Phase(2, JobState.Running)], Steps = Steps(1, 12, JobState.Ok) };
        Assert.That(JobProgress.Percent(nearEnd), Is.LessThanOrEqualTo(99));
    }

    [Test]
    public void Running_WhenThePhaseRuns_ShouldCountItsFinishedSteps()
    {
        var steps = Steps(1, 12, JobState.Pending).Select((s, i) => i < 3 ? s with { State = JobState.Ok } : i == 3 ? s with { State = JobState.Running } : s).ToList();
        var job = Maintenance(JobState.Running, [Phase(0, JobState.Ok), Phase(1, JobState.Running) with { GuestMoves = 12 }], steps);

        Assert.That(JobWeights.Running(job), Is.EqualTo((3, 12)));
    }

    [Test]
    public void Running_WhenNoPhaseRunsOrItHasOneStep_ShouldBeHidden()
    {
        var single = Maintenance(JobState.Running, [Phase(0, JobState.Running)], Steps(0, 1, JobState.Running));
        var none = Maintenance(JobState.Running, [Phase(0, JobState.Ok), Phase(1, JobState.Pending)], Steps(0, 3, JobState.Ok));
        var finished = Maintenance(JobState.Ok, [Phase(0, JobState.Running)], Steps(0, 3, JobState.Ok));

        Assert.That(JobWeights.Running(single), Is.Null);
        Assert.That(JobWeights.Running(none), Is.Null);
        Assert.That(JobWeights.Running(finished), Is.Null);
    }

    [Test]
    public void ExpectedReturns_WhenTheNodeIsEmptyAtLaunch_ShouldCountTheVmsToBringBack()
    {
        var preview = new MaintenancePreviewDto
        {
            Datacenter = new DatacenterRef("dc", "Paris", default), Node = "pve1", Operations = MaintenanceOperations.Return,
            PendingReturn = [.. Enumerable.Range(0, 15).Select(i => new MaintenanceReturnDto { VmId = 100 + i, Stays = i == 14 })]
        };

        Assert.That(MaintenancePlanner.ExpectedEvacuations(preview), Is.Zero, "nœud vide : rien à évacuer");
        Assert.That(MaintenancePlanner.ExpectedReturns(preview), Is.EqualTo(14), "15 évacuées plus tôt, une laissée où elle est");
        var both = preview with
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, PendingReturn = [],
            Guests = [new MaintenanceGuestDto { VmId = 1, Target = "pve2" }, new MaintenanceGuestDto { VmId = 2, Target = "pve3" }, new MaintenanceGuestDto { VmId = 3 }]
        };
        Assert.That(MaintenancePlanner.ExpectedReturns(both), Is.EqualTo(2), "les VM que la maintenance évacue reviennent");
    }

    [Test]
    public void Overall_WhenAReturnOnlyJobBringsBackItsVms_ShouldMoveOnAtEachVmWithoutPlateau()
    {
        // "Bring back" alone: Check done, then the return of 15 VMs planned at launch; its steps known when it starts.
        JobDto At(int done) => Maintenance(JobState.Running, [Phase(0, JobState.Ok), Phase(1, JobState.Running) with { GuestMoves = 15 }],
            [.. Steps(1, 15, JobState.Pending).Select((s, i) => i < done ? s with { State = JobState.Ok } : s)]);
        var pending = Maintenance(JobState.Running, [Phase(0, JobState.Ok), Phase(1, JobState.Pending) with { GuestMoves = 15 }], []);

        var peak = JobProgress.Monotone(JobProgress.Overall(pending), 0, false);
        Assert.That(peak, Is.EqualTo(1 / 16.0).Within(1e-9), "le retour pèse ses 15 VM avant même de démarrer");
        for (var done = 1; done <= 14; done++)
        {
            var value = JobProgress.Monotone(JobProgress.Overall(At(done)), peak, false);
            Assert.That(value, Is.GreaterThan(peak), $"la barre avance à la VM {done}");
            peak = value;
        }

        Assert.That(peak, Is.EqualTo(15 / 16.0).Within(1e-9));
    }

    private static JobDto Maintenance(JobState state, IReadOnlyList<JobPhaseDto> phases, IReadOnlyList<JobStepDto> steps) => new()
    {
        Id = "m", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice",
        StartedAt = DateTimeOffset.UnixEpoch, State = state, Phases = phases, Steps = steps
    };

    private static JobPhaseDto Phase(int index, JobState state) => new() { Index = index, Label = $"Sous-tâche {index}", State = state, Planned = state != JobState.Pending };

    private static List<JobStepDto> Steps(int phase, int count, JobState state) =>
        [.. Enumerable.Range(0, count).Select(i => new JobStepDto { Index = i, Label = $"VM {100 + i}", State = state, Phase = phase })];
}
