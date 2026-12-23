using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Jobs seen running by a tab: reread at SignalR reconnection (end or interruption missed during the outage).</summary>
[TestFixture]
public sealed class RunningJobsSeenTests
{
    private static JobDto Job(string id, JobState state) => new()
    {
        Id = id, Tool = "maintenance", Title = "Maintenance", DatacenterId = "dc", DatacenterName = "Lyon Lab", RequestedBy = "demo", State = state
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Note_WhenAJobRunsThenEnds_ShouldFollowItUntilItsEnd", Note_WhenAJobRunsThenEnds_ShouldFollowItUntilItsEnd),
            ("Note_WhenCapacityIsExceeded_ShouldForgetTheOldest", Note_WhenCapacityIsExceeded_ShouldForgetTheOldest),
            ("Forget_WhenTheJobIsGone_ShouldStopFollowingIt", Forget_WhenTheJobIsGone_ShouldStopFollowingIt),
            ("Note_WhenAFinishedJobArrivesFirst_ShouldNotFollowIt", Note_WhenAFinishedJobArrivesFirst_ShouldNotFollowIt));

        void Note_WhenAJobRunsThenEnds_ShouldFollowItUntilItsEnd()
        {
            var seen = new RunningJobsSeen();

            seen.Note(Job("j1", JobState.Running));
            seen.Note(Job("j2", JobState.Waiting));
            seen.Note(Job("j1", JobState.Running));
            var running = seen.Ids;
            seen.Note(Job("j1", JobState.Interrupted));

            Assert.Multiple(() =>
            {
                Assert.That(running, Is.EqualTo(new[] { "j2", "j1" }), "en cours, sans doublon");
                Assert.That(seen.Ids, Is.EqualTo(new[] { "j2" }), "fini : oublié");
            });
        }

        void Note_WhenCapacityIsExceeded_ShouldForgetTheOldest()
        {
            var seen = new RunningJobsSeen(capacity: 2);

            seen.Note(Job("j1", JobState.Running));
            seen.Note(Job("j2", JobState.Running));
            seen.Note(Job("j3", JobState.Running));

            Assert.That(seen.Ids, Is.EqualTo(new[] { "j2", "j3" }));
        }

        void Forget_WhenTheJobIsGone_ShouldStopFollowingIt()
        {
            var seen = new RunningJobsSeen();
            seen.Note(Job("j1", JobState.Running));

            seen.Forget("j1");

            Assert.That(seen.Ids, Is.Empty);
        }

        void Note_WhenAFinishedJobArrivesFirst_ShouldNotFollowIt()
        {
            var seen = new RunningJobsSeen();

            seen.Note(Job("j1", JobState.Ok));

            Assert.That(seen.Ids, Is.Empty);
        }
    }
}
