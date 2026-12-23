using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Packages job page: failed VMs to retry, kept snapshots to delete and their list.</summary>
[TestFixture]
public sealed class PackagesJobActionsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FailedTargets_WhenABulkJobEndsWithFailures_ShouldGiveOnlyTheFailedVmsButNotTheOneWaitingForItsAgent", FailedTargets_WhenABulkJobEndsWithFailures_ShouldGiveOnlyTheFailedVmsButNotTheOneWaitingForItsAgent),
            ("SnapshotList_ShouldListEachVmAndItsSnapshotOnALine", SnapshotList_ShouldListEachVmAndItsSnapshotOnALine),
            ("RunningOn_WhenAnUpdateStillRunsOnTheVm_ShouldGiveItsJobAndNullOtherwise", RunningOn_WhenAnUpdateStillRunsOnTheVm_ShouldGiveItsJobAndNullOtherwise),
            ("FailedTargets_WhenASingleJobFailedBeforeItsSummary_ShouldTakeTheVmOfItsOrigin", FailedTargets_WhenASingleJobFailedBeforeItsSummary_ShouldTakeTheVmOfItsOrigin),
            ("FailedTargets_WhenRunningOrAllDone_ShouldBeEmpty (JobState.Running)", () => FailedTargets_WhenRunningOrAllDone_ShouldBeEmpty(JobState.Running)),
            ("FailedTargets_WhenRunningOrAllDone_ShouldBeEmpty (JobState.Ok)", () => FailedTargets_WhenRunningOrAllDone_ShouldBeEmpty(JobState.Ok)));

        void FailedTargets_WhenABulkJobEndsWithFailures_ShouldGiveOnlyTheFailedVmsButNotTheOneWaitingForItsAgent()
        {
            var job = Job(ToolIds.BulkGuestPackages, JobState.Error,
                Step("web-01 (101)", JobState.Ok), Step("web-02 (102)", JobState.Error), Step("sql-01 (103)", JobState.Interrupted), Step("win-01 (104)", JobState.Error));
            GuestPackagesOutcomeDto[] outcomes = [Outcome(101, true), Outcome(104, false) with { AgentLost = 2 }, Outcome(105, false)];

            var failed = PackagesJobActions.FailedTargets(job, outcomes);

            Assert.Multiple(() =>
            {
                Assert.That(failed.Select(t => t.VmId), Is.EqualTo(new[] { 102, 103, 105 }), "104 a « Reprendre le suivi »");
                Assert.That(failed.Select(t => t.DatacenterId), Has.All.EqualTo("dc1"));
            });
        }

        void RunningOn_WhenAnUpdateStillRunsOnTheVm_ShouldGiveItsJobAndNullOtherwise()
        {
            // Second update started 4 s after the first on the same CT, "OK" in 3 s without doing anything.
            var single = Job(ToolIds.GuestPackages, JobState.Running, Step("Snapshot avant-maj-0811-141705 de ct-1", JobState.Running)) with { Id = "j1", Origin = "/datacenters/dc1/vms/141056" };
            var bulk = Job(ToolIds.BulkGuestPackages, JobState.Running, Step("web-01 (101)", JobState.Ok), Step("web-02 (102)", JobState.Pending)) with { Id = "j2" };
            var ended = Job(ToolIds.GuestPackages, JobState.Error) with { Id = "j3", Origin = "/datacenters/dc1/vms/103" };
            var other = Job(ToolIds.DiskMove, JobState.Running) with { Id = "j4", Origin = "/datacenters/dc1/vms/104" };
            JobDto[] jobs = [single, bulk, ended, other];

            Assert.Multiple(() =>
            {
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc1", 141056)?.Id, Is.EqualTo("j1"));
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc1", 102)?.Id, Is.EqualTo("j2"), "étape à venir d'un job groupé");
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc1", 101), Is.Null, "étape finie d'un job groupé");
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc1", 103), Is.Null, "job fini");
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc1", 104), Is.Null, "autre geste");
                Assert.That(PackagesJobActions.RunningOn(jobs, "dc2", 141056), Is.Null, "autre datacenter");
            });
        }

        void SnapshotList_ShouldListEachVmAndItsSnapshotOnALine()
        {
            GuestPackagesOutcomeDto[] outcomes = [Outcome(101, true) with { Snapshot = "avant-maj-2310-1405" }, Outcome(102, true), Outcome(103, false) with { Snapshot = "avant-maj-2310-1405" }];

            GuestPackagesOutcomeDto[] kept = [outcomes[0], outcomes[2]];
            Assert.Multiple(() =>
            {
                Assert.That(PackagesJobActions.SnapshotList(kept).Split('\n'), Has.Length.EqualTo(2).And.All.Contain("avant-maj-2310-1405"));
                Assert.That(PackagesJobActions.SnapshotList(kept), Does.StartWith("vm-101"));
            });
        }

        void FailedTargets_WhenASingleJobFailedBeforeItsSummary_ShouldTakeTheVmOfItsOrigin()
        {
            var job = Job(ToolIds.GuestPackages, JobState.Error, Step("Snapshot avant-maj-2310-1405 de web-01", JobState.Error)) with { Origin = "/datacenters/dc1/vms/101" };

            Assert.That(PackagesJobActions.FailedTargets(job, []).Select(t => t.VmId), Is.EqualTo(new[] { 101 }));
        }

        void FailedTargets_WhenRunningOrAllDone_ShouldBeEmpty(JobState state)
        {
            var job = Job(ToolIds.BulkGuestPackages, state, Step("web-01 (101)", state == JobState.Running ? JobState.Error : JobState.Ok));

            Assert.That(PackagesJobActions.FailedTargets(job, []), Is.Empty);
        }
    }

    private static JobDto Job(string tool, JobState state, params JobStepDto[] steps) => new()
    {
        Id = "j1", Tool = tool, Title = "Paquets", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "jules", State = state, Steps = steps
    };

    private static JobStepDto Step(string label, JobState state) => new() { Label = label, State = state };

    private static GuestPackagesOutcomeDto Outcome(int vmId, bool succeeded) =>
        new() { DatacenterId = "dc1", VmId = vmId, Name = $"vm-{vmId}", Succeeded = succeeded };
}
