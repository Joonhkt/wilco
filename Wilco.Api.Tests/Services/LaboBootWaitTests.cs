using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Wait for the end of the first boot of a lab clone (QEMU agent): delay in minutes, hence tested with a clock whose
///     waits pass immediately (time advances by the expected duration).
/// </summary>
[TestFixture]
public sealed class LaboBootWaitTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("PollUntilAsync_WhenTheAgentNeverAnswers_ShouldGiveUpAtTheDeadline", PollUntilAsync_WhenTheAgentNeverAnswers_ShouldGiveUpAtTheDeadline),
            ("PollUntilAsync_WhenTheAgentAnswersDuringTheWait_ShouldStopRightAway", PollUntilAsync_WhenTheAgentAnswersDuringTheWait_ShouldStopRightAway),
            ("PollUntilAsync_WhenTheDeadlineIsAlreadyPast_ShouldStillTryOnce", PollUntilAsync_WhenTheDeadlineIsAlreadyPast_ShouldStillTryOnce),
            ("PollUntilAsync_WhenCancelled_ShouldStopWaiting", () => { PollUntilAsync_WhenCancelled_ShouldStopWaiting(); return Task.CompletedTask; }));

        async Task PollUntilAsync_WhenTheAgentNeverAnswers_ShouldGiveUpAtTheDeadline()
        {
            var time = new InstantTimeProvider(_Start);
            var attempts = 0;

            var answered = await LaboService.PollUntilAsync(_ =>
            {
                attempts++;
                return Task.FromResult(false);
            }, _Start.AddMinutes(15), TimeSpan.FromSeconds(5), time, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(answered, Is.False, "délai dépassé : état propre sans la RAM");
                Assert.That(time.GetUtcNow(), Is.EqualTo(_Start.AddMinutes(15)), "abandon à l'échéance, pas avant");
                Assert.That(attempts, Is.EqualTo(15 * 60 / 5 + 1), "un appel toutes les 5 s, dernier essai à l'échéance compris");
            });
        }

        async Task PollUntilAsync_WhenTheAgentAnswersDuringTheWait_ShouldStopRightAway()
        {
            var time = new InstantTimeProvider(_Start);
            var attempts = 0;

            var answered = await LaboService.PollUntilAsync(_ => Task.FromResult(++attempts == 4), _Start.AddMinutes(15), TimeSpan.FromSeconds(5), time,
                CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(answered, Is.True);
                Assert.That(attempts, Is.EqualTo(4));
                Assert.That(time.GetUtcNow(), Is.EqualTo(_Start.AddSeconds(15)), "aucune attente après la réponse");
            });
        }

        async Task PollUntilAsync_WhenTheDeadlineIsAlreadyPast_ShouldStillTryOnce()
        {
            var time = new InstantTimeProvider(_Start);
            var attempts = 0;

            var answered = await LaboService.PollUntilAsync(_ => Task.FromResult(++attempts > 0), _Start, TimeSpan.FromSeconds(5), time, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(answered, Is.True, "une VM déjà prête n'est pas déclarée muette");
                Assert.That(attempts, Is.EqualTo(1));
            });
        }

        void PollUntilAsync_WhenCancelled_ShouldStopWaiting()
        {
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();

            Assert.That(async () => await LaboService.PollUntilAsync(_ => Task.FromResult(false), _Start.AddMinutes(15), TimeSpan.FromSeconds(5),
                new InstantTimeProvider(_Start), cancel.Token), Throws.InstanceOf<OperationCanceledException>());
        }
    }

    /// <summary>Test clock: each wait ends immediately, and the time advances by its duration.</summary>
    private sealed class InstantTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _Now = start;

        public override DateTimeOffset GetUtcNow() => _Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _Now += dueTime;
            callback(state);
            return new DoneTimer();
        }

        private sealed class DoneTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
