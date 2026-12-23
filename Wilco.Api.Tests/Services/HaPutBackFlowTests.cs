using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Putting back under HA after a removal: never tied to the request's token, every error returned.</summary>
[TestFixture]
public sealed class HaPutBackFlowTests
{
    private static readonly TimeSpan _Limit = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan _Pause = TimeSpan.FromMilliseconds(5);

    /// <summary>Simulated clock: waiting makes time advance, the limit is reached after a fixed number of reads, whatever the load.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _Ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _Ticks, by.Ticks);
    }

    private ManualClock _Clock = null!;

    [SetUp]
    public void SetUp() => _Clock = new ManualClock();

    private HaPutBackSteps Steps(Func<CancellationToken, Task<bool?>>? stillKnown = null, Func<CancellationToken, Task<bool>>? isBack = null,
        Func<CancellationToken, Task>? add = null, Func<CancellationToken, Task<string?>>? crm = null, List<CancellationToken>? tokens = null) => new(
        t => { tokens?.Add(t); return stillKnown?.Invoke(t) ?? Task.FromResult<bool?>(false); },
        t => { tokens?.Add(t); return isBack?.Invoke(t) ?? Task.FromResult(false); },
        t => { tokens?.Add(t); return add?.Invoke(t) ?? Task.CompletedTask; },
        t => { tokens?.Add(t); return crm?.Invoke(t) ?? Task.FromResult<string?>("started"); },
        (d, t) => { tokens?.Add(t); _Clock.Advance(d); return Task.CompletedTask; });

    [Test]
    public async Task RunAsync_WhenRequestIsGone_ShouldRunEveryStepWithoutACancellableToken()
    {
        var tokens = new List<CancellationToken>();
        var known = true;

        var outcome = await HaPutBackFlow.RunAsync(Steps(_ => Task.FromResult<bool?>(known = !known), tokens: tokens), _Limit, _Pause, _Clock);

        Assert.That(outcome.State, Is.EqualTo(HaPutBackState.Repaired));
        Assert.That(tokens, Is.Not.Empty);
        Assert.That(tokens.All(t => !t.CanBeCanceled), Is.True);
    }

    [Test]
    public async Task RunAsync_WhenPutBackThrowsAnyException_ShouldReturnFailedWithTheReason()
    {
        var outcome = await HaPutBackFlow.RunAsync(Steps(add: _ => throw new InvalidOperationException("armement expiré")), _Limit, _Pause, _Clock);

        Assert.That(outcome.State, Is.EqualTo(HaPutBackState.Failed));
        Assert.That(outcome.Error, Is.EqualTo("armement expiré"));
    }

    [Test]
    public async Task RunAsync_WhenAnswerLostButResourceIsBack_ShouldNotReportAFailure()
    {
        var back = false;

        var outcome = await HaPutBackFlow.RunAsync(Steps(isBack: _ => Task.FromResult(back), add: _ =>
        {
            back = true;
            throw new HttpRequestException("timeout");
        }), _Limit, _Pause, _Clock);

        Assert.That(outcome.State, Is.EqualTo(HaPutBackState.Repaired));
    }

    [Test]
    public async Task RunAsync_WhenServiceStaysInError_ShouldSayStillInError()
    {
        var outcome = await HaPutBackFlow.RunAsync(Steps(crm: _ => Task.FromResult<string?>("error")), _Limit, _Pause, _Clock);

        Assert.That(outcome.State, Is.EqualTo(HaPutBackState.StillInError));
        Assert.That(outcome.CrmState, Is.EqualTo("error"));
    }

    [Test]
    public async Task RunAsync_WhenManagerStateUnreadable_ShouldRetryUntilTheLimitBeforePuttingBack()
    {
        var reads = 0;
        var added = false;

        await HaPutBackFlow.RunAsync(Steps(_ =>
        {
            reads++;
            throw new HttpRequestException("595");
        }, add: _ =>
        {
            added = true;
            return Task.CompletedTask;
        }), _Limit, _Pause, _Clock);

        Assert.That(reads, Is.EqualTo(12), "une lecture par pause de 5 ms jusqu'à la limite de 60 ms");
        Assert.That(added, Is.True);
    }

    [Test]
    public async Task RunAsync_WhenAlreadyBackUnderHa_ShouldNotAddTwice()
    {
        var added = false;

        var outcome = await HaPutBackFlow.RunAsync(Steps(isBack: _ => Task.FromResult(true), add: _ =>
        {
            added = true;
            return Task.CompletedTask;
        }), _Limit, _Pause, _Clock);

        Assert.That(added, Is.False);
        Assert.That(outcome.State, Is.EqualTo(HaPutBackState.Repaired));
    }
    [Test]
    public async Task SettleAsync_WhenTheJobIsStoppedDuringTheMigration_ShouldWaitForTheTaskThenTheLockBeforeReturning()
    {
        var order = new List<string>();
        var taskEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var locked = 2;

        // No job token comes in: only the delay of the put-back can cut the wait (the job itself is already stopped).
        var settling = HaPutBackFlow.SettleAsync(async t => { await taskEnd.Task.WaitAsync(t); order.Add("tâche finie"); },
            _ => { order.Add(locked > 0 ? "verrou" : "libre"); return Task.FromResult(locked-- <= 0); },
            m => { order.Add("dit : " + m); return Task.CompletedTask; }, "délai", TimeSpan.FromSeconds(5), (d, t) => Task.Delay(d, t), _Pause);
        await Task.Delay(30);
        var waitedForTheTask = !settling.IsCompleted;
        taskEnd.SetResult();
        await settling;

        Assert.Multiple(() =>
        {
            Assert.That(waitedForTheTask, Is.True, "la tâche qmigrate encore en cours est attendue, même job arrêté");
            Assert.That(order, Is.EqualTo(new[] { "tâche finie", "verrou", "verrou", "libre" }), "remise seulement après la tâche et le verrou");
        });
    }

    [Test]
    public async Task SettleAsync_WhenTheLockStaysPastTheLimit_ShouldSayTheTimeoutAndReturnForThePutBack()
    {
        var said = new List<string>();

        await HaPutBackFlow.SettleAsync(_ => Task.CompletedTask, _ => Task.FromResult(false), m => { said.Add(m); return Task.CompletedTask; },
            "VM 101 encore verrouillée après 10 min", _Limit, (d, t) => Task.Delay(d, t), _Pause);

        Assert.That(said, Is.EqualTo(new[] { "VM 101 encore verrouillée après 10 min" }));
    }

    [Test]
    public async Task SettleAsync_WhenTheReadFails_ShouldSayTheReasonAndReturnForThePutBack()
    {
        var said = new List<string>();

        await HaPutBackFlow.SettleAsync(_ => Task.CompletedTask, _ => throw new InvalidOperationException("nœud injoignable"),
            m => { said.Add(m); return Task.CompletedTask; }, "délai", _Limit, (d, t) => Task.Delay(d, t), _Pause);

        Assert.That(said, Is.EqualTo(new[] { "nœud injoignable" }));
    }
}
