using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Bulk action on several VMs seen as counters: job recognized, counters, %, lists, banner line, estimated end.</summary>
[TestFixture]
public sealed class BulkJobRulesTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 17, 20, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Lists_WhenAVmWaitsForItsLock_ShouldShowItApartFromTheRunningOnes", Lists_WhenAVmWaitsForItsLock_ShouldShowItApartFromTheRunningOnes),
            ("Figures_WhenStepsAreMixed_ShouldCountEachStateOnce", Figures_WhenStepsAreMixed_ShouldCountEachStateOnce),
            ("Summary_WhenRunning_ShouldListTheFourCountersInFrench", Summary_WhenRunning_ShouldListTheFourCountersInFrench),
            ("Summary_WhenInterrupted_ShouldSayNotLaunchedAndSkipZeroCounters", Summary_WhenInterrupted_ShouldSayNotLaunchedAndSkipZeroCounters),
            ("EstimatedEnd_WhenAQuarterIsDoneAfterTenMinutes_ShouldProjectThirtyMore", EstimatedEnd_WhenAQuarterIsDoneAfterTenMinutes_ShouldProjectThirtyMore),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.Migration, true)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.Migration, true)),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.BulkPower, true)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.BulkPower, true)),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.BulkHa, true)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.BulkHa, true)),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.BulkAgent, true)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.BulkAgent, true)),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.Maintenance, false)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.Maintenance, false)),
            ("IsBulk_WhenTheToolIs_ShouldTellABulkActionApart (ToolIds.Docker, false)", () => IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(ToolIds.Docker, false)),
            ("IsBulk_WhenTheJobHasPhases_ShouldKeepTheTree", IsBulk_WhenTheJobHasPhases_ShouldKeepTheTree),
            ("Percent_WhenOneStepRemains_ShouldNotReachHundred", Percent_WhenOneStepRemains_ShouldNotReachHundred),
            ("EstimatedEnd_WhenNothingIsFinishedYet_ShouldBeUnknown", EstimatedEnd_WhenNothingIsFinishedYet_ShouldBeUnknown),
            ("EstimatedEnd_WhenAStepHasAnExpectedDuration_ShouldNotDrift", EstimatedEnd_WhenAStepHasAnExpectedDuration_ShouldNotDrift),
            ("""SplitLabel_ShouldIsolateTheVmName ("web-01 (101) pve-node-01 → pve-node-03", "web-01", " (101) pve-node-01 → pve-node-03")""", () => SplitLabel_ShouldIsolateTheVmName("web-01 (101) pve-node-01 → pve-node-03", "web-01", " (101) pve-node-01 → pve-node-03")),
            ("""SplitLabel_ShouldIsolateTheVmName ("web-01 (101)", "web-01", " (101)")""", () => SplitLabel_ShouldIsolateTheVmName("web-01 (101)", "web-01", " (101)")),
            ("""SplitLabel_ShouldIsolateTheVmName ("101", "101", "")""", () => SplitLabel_ShouldIsolateTheVmName("101", "101", "")),
            ("Width_ShouldBeAPercentWithAnInvariantDecimalPoint", Width_ShouldBeAPercentWithAnInvariantDecimalPoint));

        void Lists_WhenAVmWaitsForItsLock_ShouldShowItApartFromTheRunningOnes()
        {
            var job = Job([JobState.Running, JobState.Running, JobState.Error, JobState.Ok, JobState.Pending]);
            job = job with
            {
                Steps = [.. job.Steps.Select(s => s.Index == 1 ? s with { Watch = Watch() } : s)]
            };

            Assert.Multiple(() =>
            {
                Assert.That(BulkJobRules.Running(job).Select(s => s.Index), Is.EqualTo(new[] { 0 }));
                Assert.That(BulkJobRules.Waiting(job).Select(s => s.Index), Is.EqualTo(new[] { 1 }));
                Assert.That(BulkJobRules.Failed(job).Select(s => s.Index), Is.EqualTo(new[] { 2 }));
                Assert.That(BulkJobRules.Rest(job).Select(s => s.Index), Is.EqualTo(new[] { 3, 4 }), "faites puis en attente");
            });
        }

        void Figures_WhenStepsAreMixed_ShouldCountEachStateOnce()
        {
            var job = Job([JobState.Ok, JobState.Warning, JobState.Running, JobState.Error, JobState.Pending, JobState.Pending]);

            var figures = BulkJobRules.Figures(job);

            Assert.Multiple(() =>
            {
                Assert.That(figures, Is.EqualTo(new BulkJobFigures(2, 1, 1, 2, 6)));
                Assert.That(figures.Percent, Is.EqualTo(50), "faites et en échec sur le total");
            });
        }

        void Summary_WhenRunning_ShouldListTheFourCountersInFrench()
        {
            var job = Job([JobState.Ok, JobState.Ok, JobState.Running, JobState.Error, JobState.Pending]);

            Assert.That(BulkJobRules.Summary(job), Is.EqualTo("2 faites · 1 en cours · 1 en échec · 1 en attente"));
        }

        void Summary_WhenInterrupted_ShouldSayNotLaunchedAndSkipZeroCounters()
        {
            var job = Job([JobState.Ok, JobState.Skipped, JobState.Skipped]) with { State = JobState.Cancelled, EndedAt = _Start.AddMinutes(5) };

            Assert.That(BulkJobRules.Summary(job), Is.EqualTo("1 faite · 2 non lancées"));
        }

        void EstimatedEnd_WhenAQuarterIsDoneAfterTenMinutes_ShouldProjectThirtyMore()
        {
            var job = Job([JobState.Ok, JobState.Running, JobState.Pending, JobState.Pending]);

            Assert.That(BulkJobRules.EstimatedEnd(job, _Start.AddMinutes(10)), Is.EqualTo(_Start.AddMinutes(40)));
        }

        void IsBulk_WhenTheToolIs_ShouldTellABulkActionApart(string tool, bool expected) =>
            Assert.That(BulkJobRules.IsBulk(Job([JobState.Ok]) with { Tool = tool }), Is.EqualTo(expected));

        void IsBulk_WhenTheJobHasPhases_ShouldKeepTheTree() =>
            Assert.That(BulkJobRules.IsBulk(Job([JobState.Ok]) with { Phases = [new JobPhaseDto { Label = "Évacuer" }] }), Is.False);

        void Percent_WhenOneStepRemains_ShouldNotReachHundred() =>
            Assert.That(BulkJobRules.Figures(Job([.. Enumerable.Repeat(JobState.Ok, 299), JobState.Running])).Percent, Is.EqualTo(99));

        void EstimatedEnd_WhenNothingIsFinishedYet_ShouldBeUnknown() =>
            Assert.That(BulkJobRules.EstimatedEnd(Job([JobState.Running, JobState.Pending]), _Start.AddMinutes(10)), Is.Null);

        // Windows installation (90 min configured) after a 2 min step: end at 1 h 32 from the start, without drifting while waiting.
        void EstimatedEnd_WhenAStepHasAnExpectedDuration_ShouldNotDrift()
        {
            var job = Job([JobState.Ok, JobState.Running, JobState.Pending]);
            job = job with
            {
                Steps = [job.Steps[0], job.Steps[1] with { ExpectedSeconds = 90 * 60, StartedAt = _Start.AddMinutes(2) }, job.Steps[2]]
            };

            Assert.That(BulkJobRules.EstimatedEnd(job, _Start.AddMinutes(2)), Is.EqualTo(_Start.AddMinutes(94)));
            Assert.That(BulkJobRules.EstimatedEnd(job, _Start.AddMinutes(62)), Is.EqualTo(_Start.AddMinutes(94)));
        }

        void SplitLabel_ShouldIsolateTheVmName(string label, string name, string tail) =>
            Assert.That(BulkJobRules.SplitLabel(label), Is.EqualTo((name, tail)));

        void Width_ShouldBeAPercentWithAnInvariantDecimalPoint() =>
            Assert.That(BulkJobRules.Width(1, 3), Is.EqualTo("33.33%"));
    }

    private static JobDto Job(IReadOnlyList<JobState> states) => new()
    {
        Id = "j1",
        Tool = ToolIds.BulkPower,
        Title = "Démarrer : 3 VM",
        DatacenterId = "dc",
        DatacenterName = "Paris",
        RequestedBy = "alice",
        StartedAt = _Start,
        State = JobState.Running,
        Steps = [.. states.Select((s, i) => new JobStepDto { Index = i, Label = $"vm-{i} ({100 + i})", State = s })]
    };

    private static JobWatchDto Watch() => new() { Reason = "Sauvegarde en cours", Measure = "libre vers 21:05" };
}
