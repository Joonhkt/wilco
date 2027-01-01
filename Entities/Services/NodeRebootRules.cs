namespace Entities.Services;

/// <summary>What the readings of a node that was asked to shut down or reboot prove.</summary>
public enum NodeStopVerdict
{
    /// <summary>No proof: the node may still be running (reading impossible, passing "offline" from the cluster).</summary>
    Waiting,

    /// <summary>Shutdown proven: no more answer to the probe (ping, otherwise TCP 22) several times in a row.</summary>
    Stopped,

    /// <summary>Reboot proven: the node is read online again with a shorter uptime than before the request.</summary>
    Restarted
}

/// <summary>
///     Pure core of waiting for a node to shut down or reboot (the uptime confirms that it did turn off). A node is only said to be
///     stopped on proof: the probe fails several times in a row, or its uptime read again is lower than before (it has rebooted).
///     A cluster reading that cannot be done, or a single passing "offline" while services stop, proves nothing. Shared by node
///     maintenance, the rolling reboot of the cluster, the cluster shutdown and the removal of a node.
/// </summary>
public static class NodeRebootRules
{
    /// <summary>
    ///     Uptime of a node as read by the cluster, only if it is seen online (offline or unreadable: null, since the uptime of an
    ///     offline node is not a reading).
    /// </summary>
    public static long? OnlineUptime(bool? online, long uptimeSeconds) => online == true ? uptimeSeconds : null;

    /// <summary>
    ///     Uptime below which a node has started since the request: never more than the time elapsed since then. A reading taken a little
    ///     earlier (2h57 after 2h58) is thus no longer a reboot. 0 (unknown): stays unknown.
    /// </summary>
    public static long Reference(long uptimeBefore, TimeSpan sinceRequest) => Math.Min(uptimeBefore, Math.Max(0, (long)sinceRequest.TotalSeconds));

    /// <summary>Rebooted: read online again with a shorter uptime than before the request (unknown, 0: never).</summary>
    public static bool Restarted(long uptimeBefore, long? uptimeRead) => uptimeBefore > 0 && uptimeRead is { } read && read < uptimeBefore;

    /// <summary>Consecutive probe failures after an attempt: an answer resets the count to zero (two spaced losses prove nothing).</summary>
    public static int NextFailures(bool probeReached, int consecutiveFailures) => probeReached ? 0 : consecutiveFailures + 1;

    /// <summary>
    ///     No longer answers: enough consecutive probe failures (<paramref name="failuresToConfirm" />, setting
    ///     "maintenance.arret.echecs-preuve"), the last probe having failed.
    /// </summary>
    public static bool Unreachable(bool probeReached, int consecutiveFailures, int failuresToConfirm) =>
        !probeReached && consecutiveFailures >= Math.Max(1, failuresToConfirm);

    /// <summary>
    ///     Decision at each reading. <paramref name="uptimeBefore" />: uptime read just before the request (0 if unknown);
    ///     <paramref name="uptimeRead" />: uptime read now, null if the node is not read online; <paramref name="probeReached" />:
    ///     the probe has just answered; <paramref name="consecutiveFailures" />: consecutive probe failures, last one included;
    ///     <paramref name="failuresToConfirm" />: consecutive failures that prove the shutdown.
    /// </summary>
    public static NodeStopVerdict Decide(long uptimeBefore, long? uptimeRead, bool probeReached, int consecutiveFailures, int failuresToConfirm)
    {
        if (Restarted(uptimeBefore, uptimeRead))
            return NodeStopVerdict.Restarted;
        return Unreachable(probeReached, consecutiveFailures, failuresToConfirm) ? NodeStopVerdict.Stopped : NodeStopVerdict.Waiting;
    }

    /// <summary>
    ///     Read online without having restarted: "not stopped yet", unless its stop was seen. The cluster may still give, for a few seconds after the
    ///     return, the uptime from before the restart.
    /// </summary>
    public static bool StillRunning(bool stopSeen, bool? online, bool restarted) => !stopSeen && online == true && !restarted;

    /// <summary>The shutdown is established (proof by the probe or by the uptime): waiting for the node to come back can then start.</summary>
    public static bool IsConfirmed(NodeStopVerdict verdict) => verdict != NodeStopVerdict.Waiting;
}
