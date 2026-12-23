using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Attempts refused by anti-brute-force: a single log row per lockout, even for simultaneous tries.</summary>
[TestFixture]
public sealed class BlockedLoginNoticesTests
{
    [Test]
    public void ShouldRecord_WhenCalledConcurrently_ShouldAnswerTrueOnce()
    {
        var notices = new BlockedLoginNotices(TimeProvider.System);
        var until = DateTimeOffset.UtcNow.AddMinutes(5);
        const int threads = 4;
        var doubled = 0;

        for (var round = 0; round < 200; round++)
        {
            var user = "compte-" + round;
            var answers = 0;
            using var start = new Barrier(threads);
            var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                if (notices.ShouldRecord(user, null, until))
                    Interlocked.Increment(ref answers);
            })).ToList();
            workers.ForEach(w => w.Start());
            workers.ForEach(w => w.Join());
            if (answers != 1)
                doubled++;
        }

        Assert.That(doubled, Is.Zero, "un seul « oui » par blocage, quel que soit le nombre d'essais simultanés");
    }
}
