namespace Entities.Services;

/// <summary>
///     "disk-sed-scan" reads, for each disk of the node, whether it can encrypt by itself (SED, TCG Opal or Enterprise) and whether
///     locking is enabled. Read only: nvme id-ctrl (OACS), nvme security-recv protocol 1 ComID 1 (level 0 discovery, read only by
///     the standard), smartctl -i and --identify (SATA), sedutil-cli --query if it is already there. Never any installation, never a
///     security-send or other command that changes the state of a disk. Output read by <see cref="DiskSedRules.Parse" />.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "disk-sed-scan".</summary>
    public const int SedScanSince = 69;
}
