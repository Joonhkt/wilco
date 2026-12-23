using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Bulk start in Proxmox order, driven by the job engine: groups one after the other, "up" pause and node delay on
///     the application clock, interruption during a pause.
/// </summary>
[TestFixture]
public sealed class StartupOrderStepsTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");

    private sealed record Vm(int VmId, GuestStartup Startup);

    private static Vm G(int vmId, int? order = null, int? up = null) => new(vmId, new GuestStartup(order, up, null));

    /// <summary>Clock whose timers only fire on <see cref="FireAll" />: each requested pause is recorded.</summary>
    private sealed class PauseClock : TimeProvider
    {
        private readonly List<(TimeSpan Due, Action Fire)> _Timers = [];

        public TaskCompletionSource Armed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<TimeSpan> Delays
        {
            get
            {
                lock (_Timers)
                    return [.. _Timers.Select(t => t.Due)];
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_Timers)
                _Timers.Add((dueTime, () => callback(state)));
            Armed.TrySetResult();
            return new Idle();
        }

        public void FireAll()
        {
            List<Action> fire;
            lock (_Timers)
                fire = [.. _Timers.Select(t => t.Fire)];
            foreach (var f in fire)
                f();
        }

        private sealed class Idle : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("Flat_ShouldStartTheGroupsInOrderAndWaitTheUpPauseBetweenThem", Flat_ShouldStartTheGroupsInOrderAndWaitTheUpPauseBetweenThem),
            ("Flat_WhenTheNodeHasAStartDelay_ShouldWaitItBeforeTheFirstGuest", Flat_WhenTheNodeHasAStartDelay_ShouldWaitItBeforeTheFirstGuest),
            ("Flat_WhenTheJobIsInterruptedDuringAPause_ShouldNotStartTheNextGroup", Flat_WhenTheJobIsInterruptedDuringAPause_ShouldNotStartTheNextGroup),
            ("Flat_WhenThePlanIsPlain_ShouldOnlyHaveTheGuestSteps", Flat_WhenThePlanIsPlain_ShouldOnlyHaveTheGuestSteps));

        async Task Flat_ShouldStartTheGroupsInOrderAndWaitTheUpPauseBetweenThem()
        {
            var clock = new PauseClock();
            var order = new List<int>();
            var steps = Steps([G(104), G(103, 2), G(102, 1), G(101, 1, up: 30)], 0, order, clock);

            var runner = Runner();
            var started = await runner.StartAsync(ToolIds.BulkPower, "Démarrer 4 VM", TestData.Datacenter(), _User, steps, 4);
            await clock.Armed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            int[] beforePause;
            lock (order)
                beforePause = [.. order.Order()];
            clock.FireAll();
            var done = await WaitAsync(runner, started.Id);

            Assert.Multiple(() =>
            {
                Assert.That(beforePause, Is.EqualTo(new[] { 101, 102 }), "pendant la pause, seul le premier groupe est lancé");
                Assert.That(clock.Delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(30) }));
                Assert.That(order.Skip(2), Is.EqualTo(new[] { 103, 104 }), "ordre 2, puis les VM sans ordre");
                Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
                {
                    "101", "102", string.Format(CultureInfo.CurrentCulture, Messages.Startup_Step_Pause, 30, ClusterPowerRules.GroupLabel(2)), "103",
                    string.Format(CultureInfo.CurrentCulture, Messages.Startup_Step_Next, ClusterPowerRules.GroupLabel(null)), "104"
                }));
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
            });
        }

        async Task Flat_WhenTheNodeHasAStartDelay_ShouldWaitItBeforeTheFirstGuest()
        {
            var clock = new PauseClock();
            var order = new List<int>();
            var steps = Steps([G(101), G(102)], 20, order, clock);

            var runner = Runner();
            var started = await runner.StartAsync(ToolIds.BulkPower, "Démarrer 2 VM", TestData.Datacenter(), _User, steps, 4);
            await clock.Armed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            int launched;
            lock (order)
                launched = order.Count;
            clock.FireAll();
            var done = await WaitAsync(runner, started.Id);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.Zero, "rien avant le délai du nœud");
                Assert.That(clock.Delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(20) }));
                Assert.That(done.Steps[0].Label, Is.EqualTo(StartupOrderSteps.NodeDelayLabel(20)));
                Assert.That(order.Order(), Is.EqualTo(new[] { 101, 102 }));
            });
        }

        async Task Flat_WhenTheJobIsInterruptedDuringAPause_ShouldNotStartTheNextGroup()
        {
            var clock = new PauseClock();
            var order = new List<int>();
            var steps = Steps([G(101, 1, up: 60), G(102, 2)], 0, order, clock);
            var runner = Runner();

            var started = await runner.StartAsync(ToolIds.BulkPower, "Démarrer 2 VM", TestData.Datacenter(), _User, steps, 4);
            await clock.Armed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id);

            Assert.Multiple(() =>
            {
                Assert.That(order, Is.EqualTo(new[] { 101 }), "le groupe suivant n'est jamais lancé");
                Assert.That(done.Steps[^1].State, Is.Not.EqualTo(JobState.Ok));
            });
        }

        Task Flat_WhenThePlanIsPlain_ShouldOnlyHaveTheGuestSteps()
        {
            var steps = Steps([G(102, up: 30), G(101)], 0, [], new PauseClock());

            Assert.Multiple(() =>
            {
                Assert.That(steps.Select(s => s.Label), Is.EqualTo(new[] { "101", "102" }), "sans ordre ni délai : les seules VM, comme avant");
                Assert.That(steps.Any(s => s.Guard), Is.False);
            });
            return Task.CompletedTask;
        }
    }

    private static IReadOnlyList<JobStep> Steps(IEnumerable<Vm> guests, int nodeDelay, List<int> order, TimeProvider clock) =>
        StartupOrderSteps.Flat(StartupOrderRules.Start(guests, g => g.VmId, g => g.Startup, nodeDelay),
            g => new JobStep(g.VmId.ToString(CultureInfo.InvariantCulture), _ =>
            {
                lock (order)
                    order.Add(g.VmId);
                return Task.FromResult<string?>(null);
            }), g => new TokenArmingWrite("start", g.VmId, null), clock);

    private static JobRunner Runner() => new(Substitute.For<ITaskTracker>(), Armed(), Substitute.For<ITokenArmingGrants>(), Substitute.For<IAuditService>(),
        Substitute.For<IHubNotifier>(), Substitute.For<IJobRepository>(), Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(),
        CatalogSettings.With(), TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);

    private static IArmingService Armed()
    {
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        return arming;
    }

    private static async Task<JobDto> WaitAsync(JobRunner runner, string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (runner.Get(id) is not { IsFinished: true })
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Job non fini à temps");
            await Task.Delay(20);
        }

        return runner.Get(id)!;
    }
}
