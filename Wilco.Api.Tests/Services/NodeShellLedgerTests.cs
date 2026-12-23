using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Slots for a node's shells through the key: atomic limit, slot given back once, expiry without purge.</summary>
[TestFixture]
public sealed class NodeShellLedgerTests
{
    /// <summary>Clock whose timers are triggered by hand.</summary>
    private sealed class ManualTimers : TimeProvider
    {
        public List<(TimerCallback Callback, bool Disposed, Timer Handle)> Timers { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var handle = new Timer(this, Timers.Count);
            Timers.Add((callback, false, handle));
            return handle;
        }

        public void Fire(int index)
        {
            if (!Timers[index].Disposed)
                Timers[index].Callback(null);
        }

        public sealed class Timer(ManualTimers owner, int index) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => owner.Timers[index] = owner.Timers[index] with { Disposed = true };

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Test]
    public void Ledger_WhenOpeningInParallelReleasingOrNeverConnecting_ShouldHoldTheLimitAndCloseOnTime()
    {
        Scenarios.Run(
            ("20 ouvertures en parallèle, limite 3 : 3 places exactement", () =>
            {
                var ledger = new NodeShellLedger(TimeProvider.System);
                var granted = 0;
                Parallel.For(0, 20, i =>
                {
                    if (ledger.TryReserve("s" + i, "jules", 3, out _))
                        Interlocked.Increment(ref granted);
                });
                Assert.That((granted, ledger.Count("jules")), Is.EqualTo((3, 3)));
            }),
            ("place rendue deux fois (fin puis exception) : rendue une seule fois", () =>
            {
                var ledger = new NodeShellLedger(TimeProvider.System);
                ledger.TryReserve("a", "jules", 3, out _);
                ledger.TryReserve("b", "jules", 3, out _);
                Assert.That((ledger.Release("a"), ledger.Release("a"), ledger.Count("jules")), Is.EqualTo((true, false, 1)));
            }),
            ("limite atteinte : refus avec le nombre tenu, puis accepté après une place rendue", () =>
            {
                var ledger = new NodeShellLedger(TimeProvider.System);
                ledger.TryReserve("a", "jules", 1, out _);
                Assert.That((ledger.TryReserve("b", "jules", 1, out var open), open), Is.EqualTo((false, 1)));
                ledger.Release("a");
                Assert.That(ledger.TryReserve("b", "jules", 1, out _), Is.True);
            }),
            ("session jamais reliée : fermée à l'échéance, sans autre ouverture ; reliée avant : rien", () =>
            {
                var timers = new ManualTimers();
                var ledger = new NodeShellLedger(timers);
                var closed = new List<string>();
                ledger.Arm("jamais", TimeSpan.FromSeconds(60), () => { closed.Add("jamais"); return Task.CompletedTask; });
                ledger.Arm("reliee", TimeSpan.FromSeconds(60), () => { closed.Add("reliee"); return Task.CompletedTask; });
                Assert.That(ledger.Disarm("reliee"), Is.True);
                timers.Fire(0);
                timers.Fire(1);
                timers.Fire(0);
                Assert.That(closed, Is.EqualTo(new[] { "jamais" }));
            }));
    }
}
