using Entities.Models;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Log of a finished Semaphore task: read again until it no longer moves, kept only once whole.</summary>
[TestFixture]
public sealed class ClientCheckTasksTests
{
    private static readonly DateTimeOffset _Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task OutputAsync_WhenTheLastLinesComeAfterTheEnd_ShouldKeepTheWholeLog()
    {
        var time = new InstantTimeProvider(_Start);
        var (tasks, semaphore) = Tasks(time, () => Lines("PLAY"), () => Lines("PLAY", "RECAP"), () => Lines("PLAY", "RECAP"));

        var first = await tasks.OutputAsync(1, Ended(_Start), CancellationToken.None);
        var kept = await tasks.OutputAsync(1, Ended(_Start), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { "PLAY", "RECAP" }));
            Assert.That(kept, Is.EqualTo(first));
            Assert.That(Readings(semaphore), Is.EqualTo(3), "two identical readings, then kept");
            Assert.That(time.GetUtcNow() - _Start, Is.EqualTo(TimeSpan.FromSeconds(4)));
        });
    }

    [Test]
    public async Task OutputAsync_WhenTheLogStillMoves_ShouldStopAfterFourReadingsAndNotKeepIt()
    {
        var (tasks, semaphore) = Tasks(new InstantTimeProvider(_Start), () => Lines("1"), () => Lines("1", "2"),
            () => throw ApiException.ConnectorUnavailable("Semaphore : pas de réponse (essai)"), () => Lines("1", "2", "3"), () => Lines("1", "2", "3", "4"));

        var first = await tasks.OutputAsync(1, Ended(_Start), CancellationToken.None);
        var readings = Readings(semaphore);
        var next = await tasks.OutputAsync(1, Ended(_Start), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { "1", "2", "3" }), "a reading that fails loses nothing");
            Assert.That(readings, Is.EqualTo(4));
            Assert.That(next, Has.Count.EqualTo(4), "read again: a log that may be cut is never kept");
        });
    }

    [Test]
    public async Task OutputAsync_WhenTheTaskEndedLongAgo_ShouldReadItOnce()
    {
        var (tasks, semaphore) = Tasks(new InstantTimeProvider(_Start), () => Lines("PLAY", "RECAP"));

        await tasks.OutputAsync(1, Ended(_Start.AddHours(-1)), CancellationToken.None);

        Assert.That(Readings(semaphore), Is.EqualTo(1));
    }

    private static (ClientCheckTasks Tasks, ISemaphoreClient Semaphore) Tasks(TimeProvider time, params Func<IReadOnlyList<SemaphoreOutputLine>>[] readings)
    {
        var semaphore = Substitute.For<ISemaphoreClient>();
        var next = 0;
        semaphore.GetTaskOutputAsync(1, 42, Arg.Any<CancellationToken>()).Returns(_ => readings[Math.Min(next++, readings.Length - 1)]());
        return (new ClientCheckTasks(semaphore, CatalogSettings.With(), time), semaphore);
    }

    private static int Readings(ISemaphoreClient semaphore) => semaphore.ReceivedCalls().Count();

    private static SemaphoreTaskDto Ended(DateTimeOffset at) => new() { Id = 42, Status = SemaphoreTaskStatus.Success, End = at };

    private static IReadOnlyList<SemaphoreOutputLine> Lines(params string[] texts) => [.. texts.Select(t => new SemaphoreOutputLine { Output = t })];
}
