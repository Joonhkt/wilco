namespace Entities.Services;

/// <summary>
///     "Clean up the alerts" and BlueStore's past slow operations: "ceph-config-get &lt;key&gt;" reads, without changing anything,
///     the lifetime of the alert (<c>bluestore_slow_ops_warn_lifetime</c>, the only accepted key); "ceph-mute CODE:seconds" mutes
///     the alert for that duration (<c>ceph health mute</c>, never <c>--sticky</c>: Ceph shows it again by itself if it gets
///     worse). Strict allowlist of codes (<see cref="CephPastAlertRules.SlowOpAlert" /> only), bounded duration; everything else is
///     refused. A single argument (the script accepts only one): the code and the duration are separated by ":". Everything sent to
///     the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-config-get" and "ceph-mute".</summary>
    public const int CephMuteSince = 32;
}
