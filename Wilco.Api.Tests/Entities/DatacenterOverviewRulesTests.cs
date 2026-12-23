using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Overview of a datacenter: tile tint, Health alerts of the datacenter, failed tasks.</summary>
[TestFixture]
public sealed class DatacenterOverviewRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("KeepGuests_WhenTheDatacenterWasNotRead_ShouldKeepTheLastKnownVms", KeepGuests_WhenTheDatacenterWasNotRead_ShouldKeepTheLastKnownVms),
            ("FailedTasks_ShouldKeepTasksInErrorMostRecentFirst", FailedTasks_ShouldKeepTasksInErrorMostRecentFirst),
            ("HaTone_WhenHaIsOffInPlaceOrInError_ShouldGiveItsTone", HaTone_WhenHaIsOffInPlaceOrInError_ShouldGiveItsTone));

        void KeepGuests_WhenTheDatacenterWasNotRead_ShouldKeepTheLastKnownVms()
        {
            GuestSummary[] previous = [new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 100, Name = "web-01" }];
            var unread = new DashboardDto
            {
                Datacenters = [new DatacenterHealth { Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), Reachable = false }]
            };
            var read = unread with
            {
                Datacenters = [new DatacenterHealth { Datacenter = new DatacenterRef("dc1", "Paris", DatacenterProtection.Test), Reachable = true }],
                Guests = [new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "web-02" }, new() { DatacenterId = "dc2", DatacenterName = "Lyon", VmId = 102, Name = "autre" }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterOverviewRules.KeepGuests(unread, "dc1", previous), Is.SameAs(previous));
                Assert.That(DatacenterOverviewRules.KeepGuests(new DashboardDto(), "dc1", previous), Is.SameAs(previous), "datacenter absent de la lecture");
                Assert.That(DatacenterOverviewRules.KeepGuests(read, "dc1", previous).Select(g => g.Name), Is.EqualTo(new[] { "web-02" }));
            });
        }

        void FailedTasks_ShouldKeepTasksInErrorMostRecentFirst()
        {
            var now = DateTimeOffset.UtcNow;
            var failed = DatacenterOverviewRules.FailedTasks(
            [
                TaskOf("a", TaskState.Error, now.AddHours(-2)), TaskOf("b", TaskState.Ok, now), TaskOf("c", TaskState.Error, now.AddMinutes(-5)),
                TaskOf("d", TaskState.Warning, now), TaskOf("e", TaskState.Running, now)
            ]);

            Assert.That(failed.Select(t => t.Upid), Is.EqualTo(new[] { "c", "a" }));
        }

        void HaTone_WhenHaIsOffInPlaceOrInError_ShouldGiveItsTone()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterOverviewRules.HaTone(new HaSummaryDto()), Is.EqualTo(OverviewTone.Neutral));
                Assert.That(DatacenterOverviewRules.HaTone(new HaSummaryDto { Enabled = true, Started = 4 }), Is.EqualTo(OverviewTone.Ok));
                Assert.That(DatacenterOverviewRules.HaTone(new HaSummaryDto { Enabled = true, Started = 3, Error = 1 }), Is.EqualTo(OverviewTone.Alert));
            });
        }
    }

    private static TaskDto TaskOf(string upid, TaskState state, DateTimeOffset startedAt) =>
        new() { Upid = upid, DatacenterId = "paris", DatacenterName = "Paris", Node = "pve-01", State = state, StartedAt = startedAt };
}
