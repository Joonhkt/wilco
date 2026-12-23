using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Migrations with local disks off a node: N at the start, one fewer at each failure, floor of 1, never raised again.</summary>
[TestFixture]
public sealed class AdaptiveGatesTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("TryEnter_WhenCapacityDroppedBelowRunning_ShouldKeepRunningOnesAndHoldTheNext", () => { TryEnter_WhenCapacityDroppedBelowRunning_ShouldKeepRunningOnesAndHoldTheNext(); return Task.CompletedTask; }),
            ("Exit_WhenCancelledWhileWaiting_ShouldNotLeakASlot", () => { Exit_WhenCancelledWhileWaiting_ShouldNotLeakASlot(); return Task.CompletedTask; }),
            ("EnterAsync_WhenFull_ShouldWaitForTheNextFreeSlot", EnterAsync_WhenFull_ShouldWaitForTheNextFreeSlot),
            ("Dispose_WhenTheLastStepLeaves_ShouldForgetTheKeyAndItsLoweredCapacity", () => { Dispose_WhenTheLastStepLeaves_ShouldForgetTheKeyAndItsLoweredCapacity(); return Task.CompletedTask; }),
            ("Join_WhenAnotherNodeKey_ShouldKeepItsOwnCapacity", () => { Join_WhenAnotherNodeKey_ShouldKeepItsOwnCapacity(); return Task.CompletedTask; }),
            ("TryEnter_WhenCapacityIsThree_ShouldLetThreeThrough", () => { TryEnter_WhenCapacityIsThree_ShouldLetThreeThrough(); return Task.CompletedTask; }),
            ("Lower_WhenAMigrationFails_ShouldRemoveOneSlotDownToOne", () => { Lower_WhenAMigrationFails_ShouldRemoveOneSlotDownToOne(); return Task.CompletedTask; }));

        void TryEnter_WhenCapacityDroppedBelowRunning_ShouldKeepRunningOnesAndHoldTheNext()
        {
            var gates = new AdaptiveGates();
            using var a = gates.Join("k", 3);
            using var b = gates.Join("k", 3);
            using var c = gates.Join("k", 3);
            using var next = gates.Join("k", 3);
            a.TryEnter();
            b.TryEnter();
            c.TryEnter();

            a.Lower();
            a.Lower();
            a.Exit();

            Assert.That(next.TryEnter(), Is.False, "2 en cours pour une capacité de 1");
            b.Exit();
            Assert.That(next.TryEnter(), Is.False, "1 en cours pour une capacité de 1");
            c.Exit();
            Assert.That(next.TryEnter(), Is.True);
        }

        void Exit_WhenCancelledWhileWaiting_ShouldNotLeakASlot()
        {
            var gates = new AdaptiveGates();
            using var first = gates.Join("k", 1);
            using var second = gates.Join("k", 1);
            using var third = gates.Join("k", 1);
            first.TryEnter();
            using var cts = new CancellationTokenSource();
            var waiting = second.EnterAsync(cts.Token);
            cts.Cancel();

            Assert.That(async () => await waiting, Throws.InstanceOf<OperationCanceledException>());
            first.Exit();
            Assert.That(third.TryEnter(), Is.True);
        }

        async Task EnterAsync_WhenFull_ShouldWaitForTheNextFreeSlot()
        {
            var gates = new AdaptiveGates();
            using var first = gates.Join("k", 1);
            using var second = gates.Join("k", 1);
            first.TryEnter();

            var waiting = second.EnterAsync(CancellationToken.None);
            Assert.That(waiting.IsCompleted, Is.False);
            first.Exit();
            await waiting.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.That(second.Held, Is.True);
        }

        void Dispose_WhenTheLastStepLeaves_ShouldForgetTheKeyAndItsLoweredCapacity()
        {
            var gates = new AdaptiveGates();
            var first = gates.Join("k", 3);
            first.Lower();
            first.Dispose();

            using var again = gates.Join("k", 3);

            Assert.That((gates.Count, again.Capacity), Is.EqualTo((1, 3)));
        }

        void Join_WhenAnotherNodeKey_ShouldKeepItsOwnCapacity()
        {
            var gates = new AdaptiveGates();
            using var one = gates.Join("dc1|pve2", 3);
            using var other = gates.Join("dc1|pve3", 3);

            one.Lower();

            Assert.That((one.Capacity, other.Capacity), Is.EqualTo((2, 3)));
        }

        void TryEnter_WhenCapacityIsThree_ShouldLetThreeThrough()
        {
            var gates = new AdaptiveGates();
            var holders = Enumerable.Range(0, 4).Select(_ => gates.Join("dc1|pve2", 3)).ToList();

            Assert.That(holders.Select(h => h.TryEnter()), Is.EqualTo(new[] { true, true, true, false }));
            holders.ForEach(h => h.Dispose());
        }

        void Lower_WhenAMigrationFails_ShouldRemoveOneSlotDownToOne()
        {
            var gates = new AdaptiveGates();
            using var holder = gates.Join("dc1|pve2", 3);

            var capacities = new[] { holder.Lower(), holder.Lower(), holder.Lower(), holder.Lower() };

            Assert.That(capacities, Is.EqualTo(new[] { 2, 1, 1, 1 }), "jamais sous 1");
        }
    }
}
