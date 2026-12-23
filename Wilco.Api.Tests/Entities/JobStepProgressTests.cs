using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Bar of each step line of a maintenance: average of the steps, apt log, Ceph, colors.</summary>
[TestFixture]
public sealed class JobStepProgressTests
{
    // Excerpt of the real log of an update: the "Get:6 … Packages" index precedes the header.
    private static readonly string[] _Header =
    [
        "Get:6 http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 Packages [408 kB]",
        "Fetched 503 kB in 0s (1,646 kB/s)",
        "Calculating upgrade...",
        "25 upgraded, 1 newly installed, 0 to remove and 0 not upgraded.",
        "Need to get 387 MB of archives."
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Apt_WhenHeaderIsNotWrittenYet_ShouldBeUnknown", Apt_WhenHeaderIsNotWrittenYet_ShouldBeUnknown),
            ("Apt_WhenOnlyTheIndexIsDownloaded_ShouldNotCountItAsAPackage", Apt_WhenOnlyTheIndexIsDownloaded_ShouldNotCountItAsAPackage),
            ("Apt_WhenAllPackagesAreDownloaded_ShouldBeTenPercent", Apt_WhenAllPackagesAreDownloaded_ShouldBeTenPercent),
            ("Apt_WhenThreeOfTwentySixAreUnpacked_ShouldAddTheirHalfShare", Apt_WhenThreeOfTwentySixAreUnpacked_ShouldAddTheirHalfShare),
            ("Apt_WhenEverythingIsConfigured_ShouldStayBelowHundred", Apt_WhenEverythingIsConfigured_ShouldStayBelowHundred),
            ("Of_WhenEvacuating3Of5Vms_ShouldBeTheMeanOfTheSteps", Of_WhenEvacuating3Of5Vms_ShouldBeTheMeanOfTheSteps),
            ("Of_WhenAStepIsRunningWithAFraction_ShouldCountIt", Of_WhenAStepIsRunningWithAFraction_ShouldCountIt),
            ("Of_WhenThePhaseIsDone_ShouldBeFullAndPendingEmpty", Of_WhenThePhaseIsDone_ShouldBeFullAndPendingEmpty),
            ("Of_WhenRunningWithoutAnyReadableFraction_ShouldStayAtZeroThenFullWhenDone", Of_WhenRunningWithoutAnyReadableFraction_ShouldStayAtZeroThenFullWhenDone),
            ("Of_WhenAVmWasPassed_ShouldNotHoldTheBarBack", Of_WhenAVmWasPassed_ShouldNotHoldTheBarBack),
            ("Of_WhenAStepFailed_ShouldKeepTheShareReached", Of_WhenAStepFailed_ShouldKeepTheShareReached),
            ("Of_WhenThePhaseWasCutByInterrupt_ShouldStopAtTheStepsLaunched", Of_WhenThePhaseWasCutByInterrupt_ShouldStopAtTheStepsLaunched),
            ("Fraction_WhenTheStepWaitsForCeph_ShouldUseTheRecovery", Fraction_WhenTheStepWaitsForCeph_ShouldUseTheRecovery),
            ("Tone_ShouldBeBlueGreenOrRed", Tone_ShouldBeBlueGreenOrRed),
            ("Overall_WhenAVmMigratesAt50InEvacuate_ShouldMoveTheMainBar", Overall_WhenAVmMigratesAt50InEvacuate_ShouldMoveTheMainBar),
            ("Monotone_WhenTheReadingDrops_ShouldNeverGoBackNorReach100BeforeTheEnd", Monotone_WhenTheReadingDrops_ShouldNeverGoBackNorReach100BeforeTheEnd),
            ("Overall_WhenAMaintenanceHasPhases_ShouldAverageThePhasesAndStayBelowHundredUntilTheEnd", Overall_WhenAMaintenanceHasPhases_ShouldAverageThePhasesAndStayBelowHundredUntilTheEnd),
            ("Overall_WhenAJobIsInterruptedAtAGate_ShouldNotCountThePhasesNeverStartedAsDone", Overall_WhenAJobIsInterruptedAtAGate_ShouldNotCountThePhasesNeverStartedAsDone));
    }

    private static void Apt_WhenHeaderIsNotWrittenYet_ShouldBeUnknown() =>
        Assert.That(JobStepProgress.Apt(["Reading package lists...", "Calculating upgrade..."]), Is.Null);

    private static void Apt_WhenOnlyTheIndexIsDownloaded_ShouldNotCountItAsAPackage() =>
        Assert.That(JobStepProgress.Apt(_Header), Is.Zero);

    private static void Apt_WhenAllPackagesAreDownloaded_ShouldBeTenPercent()
    {
        var lines = _Header.Concat(Enumerable.Range(1, 26).Select(n => $"Get:{n} http://deb.debian.org/debian trixie/main amd64 pkg{n} all 1.0 [10 kB]")).ToList();

        Assert.That(JobStepProgress.Apt(lines), Is.EqualTo(0.10).Within(1e-9));
    }

    private static void Apt_WhenThreeOfTwentySixAreUnpacked_ShouldAddTheirHalfShare()
    {
        var lines = _Header.Concat(Enumerable.Range(1, 26).Select(n => $"Get:{n} http://deb.debian.org/debian trixie/main amd64 pkg{n} all 1.0 [10 kB]"))
            .Concat([
                "Preparing to unpack .../00-tzdata_2026f-0+deb13u1_all.deb ...",
                "Unpacking tzdata (2026f-0+deb13u1) over (2026e-0+deb13u1) ...",
                "Unpacking vim-tiny (2:9.1.1230-2+deb13u1) over (2:9.1.1230-2) ...",
                "Unpacking vim-common (2:9.1.1230-2+deb13u1) over (2:9.1.1230-2) ...",
                "Unpacking vim-common (2:9.1.1230-2+deb13u1) over (2:9.1.1230-2) ..."
            ]).ToList();

        // 10% of download + 90% × 3 / (2 × 26); the repeated line does not count twice.
        Assert.That(JobStepProgress.Apt(lines), Is.EqualTo(0.10 + 0.90 * 3 / 52.0).Within(1e-9));
    }

    private static void Apt_WhenEverythingIsConfigured_ShouldStayBelowHundred()
    {
        var lines = _Header.Concat(Enumerable.Range(1, 26).SelectMany(n => new[]
            { $"Get:{n} http://deb.debian.org/debian trixie/main amd64 pkg{n} all 1.0 [10 kB]", $"Unpacking pkg{n} (1.0) ...", $"Setting up pkg{n} (1.0) ..." })).ToList();

        Assert.That(JobStepProgress.Apt(lines), Is.EqualTo(0.99));
    }

    private static void Of_WhenEvacuating3Of5Vms_ShouldBeTheMeanOfTheSteps()
    {
        var steps = Steps(JobState.Ok, JobState.Ok, JobState.Ok, JobState.Running, JobState.Pending);

        // 3 done, one running at 50%, one pending: (3 + 0.5) / 5
        Assert.That(JobStepProgress.Of(Phase(JobState.Running), steps, _ => 0.5), Is.EqualTo(0.7).Within(1e-9));
    }

    // Evacuate cut by "Stop", shown as "Interrupted 2 / 3" with a full bar.
    private static void Of_WhenThePhaseWasCutByInterrupt_ShouldStopAtTheStepsLaunched()
    {
        var now = DateTimeOffset.UtcNow;
        List<JobStepDto> steps =
        [
            new() { Index = 0, Label = "vm-0", State = JobState.Ok, StartedAt = now, EndedAt = now },
            new() { Index = 1, Label = "vm-1", State = JobState.Ok, StartedAt = now, EndedAt = now },
            new() { Index = 2, Label = "Contrôler", State = JobState.Skipped }
        ];

        Assert.That(JobStepProgress.Of(Phase(JobState.Ok), steps), Is.EqualTo(2d / 3).Within(1e-9));
    }

    private static void Of_WhenAStepIsRunningWithAFraction_ShouldCountIt() =>
        Assert.That(JobStepProgress.Of(Phase(JobState.Running), Steps(JobState.Running, JobState.Pending), _ => 0.4), Is.EqualTo(0.2).Within(1e-9));

    private static void Of_WhenThePhaseIsDone_ShouldBeFullAndPendingEmpty()
    {
        Assert.That(JobStepProgress.Of(Phase(JobState.Ok), Steps(JobState.Ok), null), Is.EqualTo(1));
        Assert.That(JobStepProgress.Of(Phase(JobState.Pending), [], null), Is.Zero);
    }

    private static void Of_WhenRunningWithoutAnyReadableFraction_ShouldStayAtZeroThenFullWhenDone()
    {
        Assert.That(JobStepProgress.Of(Phase(JobState.Running), Steps(JobState.Running), null), Is.Zero);
        Assert.That(JobStepProgress.Of(Phase(JobState.Running), [], null), Is.Zero);
        Assert.That(JobStepProgress.Of(Phase(JobState.Ok), [], null), Is.EqualTo(1));
    }

    private static void Of_WhenAVmWasPassed_ShouldNotHoldTheBarBack() =>
        Assert.That(JobStepProgress.Of(Phase(JobState.Running), Steps(JobState.Ok, JobState.Skipped, JobState.Running), _ => 0.5), Is.EqualTo(0.75).Within(1e-9));

    private static void Of_WhenAStepFailed_ShouldKeepTheShareReached() =>
        Assert.That(JobStepProgress.Of(Phase(JobState.Error), Steps(JobState.Ok, JobState.Error, JobState.Pending, JobState.Pending), null), Is.EqualTo(0.5).Within(1e-9));

    private static void Fraction_WhenTheStepWaitsForCeph_ShouldUseTheRecovery()
    {
        var step = new JobStepDto { Index = 0, Label = "Ceph sain", State = JobState.Running, Recovery = new CephRecoveryDto(6, 6, 450, 500) };

        Assert.That(JobStepProgress.Fraction(step, 0.1, null), Is.EqualTo(CephRecoveryProgress.Fraction(step.Recovery!)));
        Assert.That(JobStepProgress.Fraction(step with { Recovery = null }, 0.1, null), Is.EqualTo(0.1));
    }

    private static void Tone_ShouldBeBlueGreenOrRed()
    {
        Assert.That(JobStepProgress.Tone(JobState.Running), Is.EqualTo(JobStepTone.Running));
        Assert.That(JobStepProgress.Tone(JobState.Ok), Is.EqualTo(JobStepTone.Done));
        Assert.That(JobStepProgress.Tone(JobState.Error), Is.EqualTo(JobStepTone.Failed));
    }

    private static void Overall_WhenAVmMigratesAt50InEvacuate_ShouldMoveTheMainBar()
    {
        // Evacuate running: 1 VM done, 1 VM migrating, 2 pending; Update and Bring back coming up.
        var job = new JobDto
        {
            Id = "m", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice", StartedAt = DateTimeOffset.UnixEpoch,
            State = JobState.Running,
            Phases = [Phase(JobState.Running) with { Index = 0 }, Phase(JobState.Pending) with { Index = 1 }, Phase(JobState.Pending) with { Index = 2 }],
            Steps = [.. Steps(JobState.Ok, JobState.Running, JobState.Pending, JobState.Pending).Select(s => s with { Phase = 0 })]
        };

        var withoutReading = JobProgress.Overall(job, _ => null);
        var withReading = JobProgress.Overall(job, s => s.Index == 1 ? 0.5 : null);

        Assert.That(withoutReading, Is.EqualTo(0.25 / 3).Within(1e-9), "une VM faite sur quatre = 25 % d'Évacuer, sur trois sous-tâches");
        Assert.That(withReading, Is.EqualTo(0.375 / 3).Within(1e-9), "la migration à 50 % fait avancer la barre : (1 + 0,5) / 4 d'Évacuer");
        Assert.That(withReading, Is.GreaterThan(withoutReading));
    }

    private static void Monotone_WhenTheReadingDrops_ShouldNeverGoBackNorReach100BeforeTheEnd()
    {
        Assert.That(JobProgress.Monotone(0.30, 0.45, false), Is.EqualTo(0.45), "un journal illisible un instant ne fait pas reculer la barre");
        Assert.That(JobProgress.Monotone(0.60, 0.45, false), Is.EqualTo(0.60));
        Assert.That(JobProgress.Monotone(1.0, 0.45, false), Is.EqualTo(0.99));
        Assert.That(JobProgress.Monotone(1.0, 0.99, true), Is.EqualTo(1));
    }

    private static void Overall_WhenAMaintenanceHasPhases_ShouldAverageThePhasesAndStayBelowHundredUntilTheEnd()
    {
        // Prepare done, Evacuate at 3/5, Update pending (steps not yet known), Bring back pending: (1 + 0.6 + 0 + 0) / 4
        var job = new JobDto
        {
            Id = "m", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice", StartedAt = DateTimeOffset.UnixEpoch,
            State = JobState.Running,
            Phases = [Phase(JobState.Ok) with { Index = 0 }, Phase(JobState.Running) with { Index = 1 }, Phase(JobState.Pending) with { Index = 2 }, Phase(JobState.Pending) with { Index = 3 }],
            Steps = [.. Enumerable.Range(0, 5).Select(i => new JobStepDto { Index = i, Phase = 1, Label = $"vm-{i}", State = i < 3 ? JobState.Ok : JobState.Pending })]
        };

        Assert.That(JobProgress.Overall(job), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(JobStepProgress.Overall(job), Is.EqualTo((1 + 0.6) / 4).Within(1e-9));
        Assert.That(JobProgress.Percent(job), Is.EqualTo(40));
    }

    private static void Overall_WhenAJobIsInterruptedAtAGate_ShouldNotCountThePhasesNeverStartedAsDone()
    {
        // Interrupted during the go-ahead of the 2nd subtask, the next 2 "not started" (never scheduled) do not count;
        // a subtask skipped in its turn (scheduled, without a step) counts as done.
        var job = new JobDto
        {
            Id = "m", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc", DatacenterName = "Paris", RequestedBy = "alice", StartedAt = DateTimeOffset.UnixEpoch,
            State = JobState.Cancelled,
            Phases =
            [
                Phase(JobState.Ok) with { Index = 0, Planned = true }, Phase(JobState.Cancelled) with { Index = 1, Planned = true },
                Phase(JobState.Skipped) with { Index = 2, Planned = false }, Phase(JobState.Skipped) with { Index = 3, Planned = false },
                Phase(JobState.Skipped) with { Index = 4, Planned = true }
            ],
            Steps = [new JobStepDto { Index = 0, Phase = 1, Label = "Feu vert", State = JobState.Cancelled }]
        };

        Assert.That(JobStepProgress.Overall(job), Is.EqualTo(2 / 5.0).Within(1e-9));
    }

    private static JobPhaseDto Phase(JobState state) => new() { Index = 0, Label = "Évacuer", State = state };

    private static List<JobStepDto> Steps(params JobState[] states) =>
        [.. states.Select((s, i) => new JobStepDto { Index = i, Label = $"vm-{i}", State = s })];
}
