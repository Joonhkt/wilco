using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Waiting for a node to stop: what the probes and the uptimes read since the request prove.</summary>
[TestFixture]
public sealed class NodeStopWatchTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AlwaysReached : INodeReachability
    {
        public Task<ReachResult> PingAsync(string address, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(true));

        public Task<ReachResult> ConnectAsync(string address, int port, TimeSpan timeout, CancellationToken ct) => Task.FromResult(new ReachResult(true));
    }

    // Asked at 2h58 of uptime, the node answering every probe: a reading a little earlier is not a reboot, an uptime shorter than the wait is.
    [TestCase(10, 10_620, NodeStopVerdict.Waiting)]
    [TestCase(60, 25, NodeStopVerdict.Restarted)]
    public async Task Observe_WhenTheNodeStillAnswers_ShouldOnlyTrustAnUptimeShorterThanTheWait(int seconds, long uptime, NodeStopVerdict expected)
    {
        var clock = new Clock();
        var watch = await NodeStopWatch.StartAsync(new AlwaysReached(), clock, "192.0.2.1", TimeSpan.FromSeconds(2), 2, CancellationToken.None);

        clock.Now += TimeSpan.FromSeconds(seconds);

        Assert.That(await watch.ObserveAsync(new NodeSummary { DatacenterId = "dc1", DatacenterName = "Lab", Name = "pve1", Status = "online", UptimeSeconds = uptime }, 10_680, CancellationToken.None), Is.EqualTo(expected));
    }
}
