namespace Entities.Services;

/// <summary>
///     "Clear past events" of the Ceph page: "ceph-events-clear hours:CODE[,CODE]" mutes, non-sticky, the named transient alerts
///     (<c>ceph health mute</c>, never <c>--sticky</c>). The script validates each code again against the closed allowlist of
///     <see cref="CephEventRules.ClearableCodes" /> and the duration against its bounds; everything else is refused. Pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-events-clear".</summary>
    public const int CephEventsSince = 35;
}
