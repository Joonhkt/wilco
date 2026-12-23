using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Second inventory read after a task: never a deadline without a loop to wait for it.</summary>
[TestFixture]
public sealed class InventoryRefreshScheduleTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void ScheduleRefresh_WhenLoopRemovesEntry_ShouldStillSchedule()
    {
        var schedule = new InventoryRefreshSchedule();

        Assert.Multiple(() =>
        {
            Assert.That(schedule.Schedule("dc1", _Now.AddSeconds(5)), Is.True, "première demande : une boucle démarre");
            Assert.That(schedule.Schedule("dc1", _Now.AddSeconds(8)), Is.False, "une seconde repousse l'échéance de la boucle");
            Assert.That(schedule.Remaining("dc1", _Now.AddSeconds(6)), Is.EqualTo(TimeSpan.FromSeconds(2)), "la boucle attend l'échéance repoussée");
            Assert.That(schedule.Remaining("dc1", _Now.AddSeconds(8)), Is.Null, "échéance atteinte : la boucle retire l'entrée et lit");
            Assert.That(schedule.Schedule("dc1", _Now.AddSeconds(20)), Is.True, "la demande suivante démarre une nouvelle boucle : jamais une entrée orpheline");
        });
    }

    [Test]
    public void ScheduleRefresh_WhenRequestsRaceTheLoop_ShouldAlwaysLeaveALoopForTheLastDue()
    {
        for (var round = 0; round < 200; round++)
        {
            var schedule = new InventoryRefreshSchedule();
            var starts = 0;
            schedule.Schedule("dc1", _Now);
            starts++;
            var raced = Task.Run(() =>
            {
                if (schedule.Schedule("dc1", _Now.AddSeconds(30)))
                    Interlocked.Increment(ref starts);
            });
            // The loop reaches its deadline at the same moment.
            var wait = schedule.Remaining("dc1", _Now);
            raced.Wait();
            // Either the request pushed back the deadline (the loop is still waiting), or it started its own loop: never both missing.
            Assert.That(wait is not null || starts == 2, Is.True, $"tour {round} : échéance sans boucle");
            Assert.That(schedule.Remaining("dc1", _Now.AddSeconds(31)) is null, Is.True);
        }
    }
}
