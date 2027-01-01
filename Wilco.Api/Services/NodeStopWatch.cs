using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Tracking of the probes of a node whose shutdown or restart is awaited (core: <see cref="NodeRebootRules" />). The probe is the ping of
///     the node address, otherwise (ICMP impossible here) a TCP connection on port 22, the same as the "answers ping" step. It is
///     tried BEFORE the request: if it already did not answer (firewall between the application and the node), it proves nothing and it is
///     then the "offline" readings of the cluster, several in a row, that count as failures.
/// </summary>
internal sealed class NodeStopWatch
{
    private readonly INodeReachability _Reach;
    private readonly string _Address;
    private readonly TimeSpan _Timeout;
    private readonly TimeProvider _Time;
    private readonly DateTimeOffset _StartedAt;
    private bool _Tcp;

    private NodeStopWatch(INodeReachability reach, TimeProvider time, string address, TimeSpan timeout, int failuresToConfirm)
    {
        _Time = time;
        _StartedAt = time.GetUtcNow();
        _Reach = reach;
        _Address = address;
        _Timeout = timeout;
        FailuresToConfirm = failuresToConfirm;
    }

    /// <summary>Failures in a row that prove the shutdown ("maintenance.arret.echecs-preuve" setting).</summary>
    public int FailuresToConfirm { get; }

    /// <summary>The probe answered before the request: its failures mean something.</summary>
    public bool Usable { get; private set; }

    /// <summary>Failures in a row (probe, or "offline" readings of the cluster if the probe is not usable).</summary>
    public int Failures { get; private set; }

    /// <summary>Dernier verdict rendu.</summary>
    public NodeStopVerdict Verdict { get; private set; } = NodeStopVerdict.Waiting;

    /// <summary>Last probe: the node answered.</summary>
    public bool Reached { get; private set; }

    /// <summary>Initial try, to run before sending the shutdown or restart.</summary>
    public static async Task<NodeStopWatch> StartAsync(INodeReachability reach, TimeProvider time, string address, TimeSpan timeout, int failuresToConfirm,
        CancellationToken ct)
    {
        var watch = new NodeStopWatch(reach, time, address, timeout, failuresToConfirm);
        watch.Usable = (await watch.ProbeAsync(ct)).Reached;
        watch.Reached = watch.Usable;
        return watch;
    }

    /// <summary>Uptime below which the node has started since the request (<see cref="NodeRebootRules.Reference" />).</summary>
    public long Reference(long uptimeBefore) => NodeRebootRules.Reference(uptimeBefore, _Time.GetUtcNow() - _StartedAt);

    /// <summary>
    ///     One reading: probes the node, counts the failures in a row, returns the verdict. <paramref name="node" />: the node as the cluster
    ///     reads it now (null: unreadable, which is never a proof).
    /// </summary>
    public async Task<NodeStopVerdict> ObserveAsync(NodeSummary? node, long uptimeBefore, CancellationToken ct)
    {
        var probe = await ProbeAsync(ct);
        Reached = probe.Reached;
        if (Usable)
            Failures = probe.Reached ? 0 : Failures + 1;
        else
            Failures = node is { Online: false } ? Failures + 1 : 0;
        Verdict = NodeRebootRules.Decide(Reference(uptimeBefore), NodeRebootRules.OnlineUptime(node?.Online, node?.UptimeSeconds ?? 0), Usable ? probe.Reached : Failures == 0,
            Failures, FailuresToConfirm);
        return Verdict;
    }

    private async Task<ReachResult> ProbeAsync(CancellationToken ct)
    {
        if (!_Tcp)
        {
            var ping = await _Reach.PingAsync(_Address, _Timeout, ct);
            if (!ping.Unavailable)
                return ping;
            _Tcp = true;
        }

        return await _Reach.ConnectAsync(_Address, NodeReturnRules.SshPort, _Timeout, ct);
    }
}
