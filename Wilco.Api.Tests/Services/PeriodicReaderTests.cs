using Entities.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;
using Wilco.Api.Services.Scheduling;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Common periodic read (PBS, Network, Reports, task archive): deadline, first read, wake-up, failure.</summary>
[TestFixture]
public sealed class PeriodicReaderTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 23, 16, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(5);

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("ExecuteAsync_WhenStarted_ShouldReadThenReadAgainWhenTheIntervalChanges", ExecuteAsync_WhenStarted_ShouldReadThenReadAgainWhenTheIntervalChanges),
            ("ExecuteAsync_WhenReadFails_ShouldKeepRunning", ExecuteAsync_WhenReadFails_ShouldKeepRunning),
            ("NextDelay_WhenReadTookTime_ShouldCountFromTheStartOfTheRead", () => { NextDelay_WhenReadTookTime_ShouldCountFromTheStartOfTheRead(); return Task.CompletedTask; }),
            ("NextDelay_WhenReadLongerThanInterval_ShouldKeepTheMinimumPauseFromTheEnd", () => { NextDelay_WhenReadLongerThanInterval_ShouldKeepTheMinimumPauseFromTheEnd(); return Task.CompletedTask; }),
            ("NextDelay_WhenMinimumPauseElapsed_ShouldReadAgain", () => { NextDelay_WhenMinimumPauseElapsed_ShouldReadAgain(); return Task.CompletedTask; }));

        async Task ExecuteAsync_WhenStarted_ShouldReadThenReadAgainWhenTheIntervalChanges()
        {
            // Minimum pause at 0: read 1 is counted before the loop reads the clock; with 5 s of real pause since the end, a wake-up
            // arriving before the wait left the second read 5 s of real time away (flaky under load). The test no longer depends on the wake-up timing.
            var settings = CatalogSettings.With((TasksSettings.BackgroundMinPauseSeconds, 0));
            var time = new ManualTimeProvider(_T0);
            using var reader = new CountingReader(settings, Started(), time);

            await reader.StartAsync(CancellationToken.None);
            await reader.WaitReadsAsync(1);
            time.Advance(TimeSpan.FromMinutes(6));
            settings.Changed += Raise.Event<Action<SettingDefinition>>(TasksSettings.ArchiveIntervalMinutes);
            await reader.WaitReadsAsync(2);
            await reader.StopAsync(CancellationToken.None);

            Assert.That(reader.Reads, Is.EqualTo(2), "la première lecture au démarrage, la seconde au réveil, l'échéance (5 min par défaut) étant passée");
        }

        async Task ExecuteAsync_WhenReadFails_ShouldKeepRunning()
        {
            // Minimum pause at 0: read 1 is counted before the loop reads the clock; with 5 s of real pause since the end, a wake-up
            // arriving before the wait left the second read 5 s of real time away (flaky under load). The test no longer depends on the wake-up timing.
            var settings = CatalogSettings.With((TasksSettings.BackgroundMinPauseSeconds, 0));
            var time = new ManualTimeProvider(_T0);
            using var reader = new CountingReader(settings, Started(), time, fail: true);

            await reader.StartAsync(CancellationToken.None);
            await reader.WaitReadsAsync(1);
            time.Advance(TimeSpan.FromMinutes(6));
            settings.Changed += Raise.Event<Action<SettingDefinition>>(TasksSettings.ArchiveIntervalMinutes);
            await reader.WaitReadsAsync(2);
            await reader.StopAsync(CancellationToken.None);

            Assert.That(reader.ExecuteTask?.IsFaulted, Is.False, "une lecture en échec n'arrête jamais l'API");
        }

        void NextDelay_WhenReadTookTime_ShouldCountFromTheStartOfTheRead() =>
            Assert.That(PeriodicRules.NextDelay(TimeSpan.FromMinutes(5), _T0, _T0.AddMinutes(2), _T0.AddMinutes(2), _Pause), Is.EqualTo(TimeSpan.FromMinutes(3)));

        void NextDelay_WhenReadLongerThanInterval_ShouldKeepTheMinimumPauseFromTheEnd() =>
            Assert.That(PeriodicRules.NextDelay(TimeSpan.FromMinutes(5), _T0, _T0.AddMinutes(7), _T0.AddMinutes(7), _Pause), Is.EqualTo(_Pause));

        void NextDelay_WhenMinimumPauseElapsed_ShouldReadAgain() =>
            Assert.That(PeriodicRules.NextDelay(TimeSpan.FromMinutes(5), _T0, _T0.AddMinutes(7), _T0.AddMinutes(7).AddSeconds(5), _Pause), Is.LessThanOrEqualTo(TimeSpan.Zero));
    }

    private static IHostApplicationLifetime Started()
    {
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Returns(new CancellationToken(true));
        return lifetime;
    }

    private sealed class CountingReader(ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time, bool fail = false)
        : PeriodicReader(settings, lifetime, time, NullLogger.Instance, TasksSettings.ArchiveIntervalMinutes, minutes => TimeSpan.FromMinutes(Math.Max(1, minutes)),
            "Test : lecture en échec, nouvel essai dans {Interval}")
    {
        private int _Reads;

        public int Reads => Volatile.Read(ref _Reads);

        protected override Task ReadAsync(CancellationToken stoppingToken)
        {
            Interlocked.Increment(ref _Reads);
            return fail ? throw new InvalidOperationException("base indisponible") : Task.CompletedTask;
        }

        public async Task WaitReadsAsync(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Reads < count && DateTime.UtcNow < deadline)
                await Task.Delay(10);
            Assert.That(Reads, Is.GreaterThanOrEqualTo(count));
        }
    }
}
