namespace Entities.Services;

/// <summary>
///     "Make room" (Ceph): "ceph-space" (read only: RBD trash of each RBD pool, database and disk of the node's monitors, system
///     journal, balancer state), "ceph-trash-purge pool" (RBD trash emptied, images whose delay has expired),
///     "ceph-balancer-upmap" (balancer set to upmap mode then enabled; refused if the minimum clients are older than luminous).
///     Pool names validated again by the script. Messages in ASCII, without accents even in the comments.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the three commands: any application version (an old integer does not know them).</summary>
    public const int CephCleanupSince = NodeScriptVersion.AppBase;
}
