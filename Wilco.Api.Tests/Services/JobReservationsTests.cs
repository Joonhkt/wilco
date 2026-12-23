using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Number reserved by a launched creation: given back at the end of the job even if the creation step never ran.</summary>
[TestFixture]
public sealed class JobReservationsTests
{
    [Test]
    public void Finished_WhenTheCreationStepNeverRan_ShouldReleaseWhatTheJobStillHolds()
    {
        var released = new List<int>();
        var held = new JobReservations<int>(released.Add);

        held.Track("job1", [141, 142], finished: false);
        // The creation of 141 gave back its number itself (it may belong to another creation since); the download before 142 failed.
        held.Forget(141);
        held.Finished("job1");
        held.Finished("job1");

        Assert.That(released, Is.EqualTo(new[] { 142 }), "seul le n° encore tenu est rendu, une fois");
    }

    [Test]
    public void Track_WhenTheJobIsAlreadyFinished_ShouldReleaseAtOnce()
    {
        var released = new List<int>();
        new JobReservations<int>(released.Add).Track("job1", [141], finished: true);

        Assert.That(released, Is.EqualTo(new[] { 141 }));
    }
}
