using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Health actions: corosync and QDevice restarted, QDevice installed, ZFS pools (offline, replaced, errors cleared, scrub),
///     LVM-thin metadata grown, long SMART test, PBS probed from the node, leftover <c>__replicate_</c> snapshot deleted, system
///     disk measured (read) and cleaned. Each argument is checked here (C#) then by the script ("case" patterns, never shell
///     expansion of an argument). Everything sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the verbs of the Health actions.</summary>
    public const int HealthGesturesSince = 49;

    /// <summary>Journal size kept by "sys-clean" (MB), bounds of the script.</summary>
    public const int SysCleanMinMb = 50;

    /// <summary>Journal size kept by "sys-clean" (MB), bounds of the script.</summary>
    public const int SysCleanMaxMb = 2000;

    /// <summary>Maximum growth of the metadata of an LVM-thin pool by "lvthin-meta" (MB).</summary>
    public const int LvThinMetaMaxMb = 16384;

    /// <summary>Prefix of Proxmox replication snapshots: "replicate-snap-del" deletes nothing else.</summary>
    public const string ReplicateSnapPrefix = "__replicate_";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,63}\\z")]
    private static partial Regex ZpoolNameRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}\\z")]
    private static partial Regex DiskTokenRegex();

    [GeneratedRegex("^/dev/(sd[a-z]{1,2}|vd[a-z]{1,2}|nvme[0-9]{1,2}n[0-9]{1,2})\\z")]
    private static partial Regex KernelDiskRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.+-]{0,63}\\z")]
    private static partial Regex LvNameRegex();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,63}(/[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}){1,4}\\z")]
    private static partial Regex ZfsDatasetRegex();

    [GeneratedRegex("^__replicate_([0-9]{1,9})-[0-9]{1,4}_[0-9]{1,12}__\\z")]
    private static partial Regex ReplicateSnapRegex();

    [GeneratedRegex("^[A-Za-z0-9]([A-Za-z0-9-]{0,62})(\\.[A-Za-z0-9]([A-Za-z0-9-]{0,62}))*\\z")]
    private static partial Regex PbsHostNameRegex();

    /// <summary>ZFS pool name accepted by the script (letter first, neither "/" nor ":"), or null.</summary>
    public static string? ZpoolArgument(string? pool) => pool is not null && ZpoolNameRegex().IsMatch(pool) ? pool : null;

    /// <summary>"zpool-offline pool,disk": disk as zpool status names it (without "/"), or null.</summary>
    public static string? ZpoolOfflineArgument(string? pool, string? device) =>
        ZpoolArgument(pool) is { } p && device is not null && DiskTokenRegex().IsMatch(device) ? $"{p},{device}" : null;

    /// <summary>"zpool-replace pool,old,/dev/disk/by-id/…": the new disk only by its stable name (by-id), or null.</summary>
    public static string? ZpoolReplaceArgument(string? pool, string? oldDevice, string? byIdPath) =>
        ZpoolOfflineArgument(pool, oldDevice) is { } head && IsByIdPath(byIdPath) ? $"{head},{byIdPath}" : null;

    /// <summary>Path /dev/disk/by-id/&lt;name&gt; (a single level, safe characters).</summary>
    public static bool IsByIdPath(string? path) =>
        path is not null && path.StartsWith("/dev/disk/by-id/", StringComparison.Ordinal) && DiskTokenRegex().IsMatch(path["/dev/disk/by-id/".Length..]);

    /// <summary>"lvthin-meta vg/pool,MB": growth rounded up to the next MB, from 1 to <see cref="LvThinMetaMaxMb" />, or null.</summary>
    public static string? LvThinMetaArgument(string? vg, string? pool, long growthBytes)
    {
        if (vg is null || pool is null || !LvNameRegex().IsMatch(vg) || !LvNameRegex().IsMatch(pool) || growthBytes <= 0)
            return null;
        var mb = (growthBytes + 1024 * 1024 - 1) / (1024 * 1024);
        return mb <= LvThinMetaMaxMb ? $"{vg}/{pool},{mb.ToString(CultureInfo.InvariantCulture)}" : null;
    }

    /// <summary>"smart-test disk": /dev/disk/by-id/… or /dev/sdX, /dev/vdX, /dev/nvmeXnY, or null.</summary>
    public static string? SmartTestArgument(string? device) => device is not null && (IsByIdPath(device) || KernelDiskRegex().IsMatch(device)) ? device : null;

    /// <summary>"pbs-probe server": IPv4 or host name (port 8007 is fixed by the script), or null.</summary>
    public static string? PbsProbeArgument(string? server) =>
        server is not null && server.Length <= 253 && (IsRouteTarget(server) || PbsHostNameRegex().IsMatch(server) && !server.All(c => char.IsAsciiDigit(c) || c == '.'))
            ? server
            : null;

    /// <summary>
    ///     "replicate-snap-del volume@__replicate_&lt;n&gt;-&lt;job&gt;_&lt;timestamp&gt;__": only a replication snapshot, of the volume of a VM or
    ///     container whose number is that of the snapshot (and of the failed job), or null.
    /// </summary>
    public static string? ReplicateSnapArgument(string? dataset, string? snapshot, int vmId)
    {
        if (dataset is null || snapshot is null || !ZfsDatasetRegex().IsMatch(dataset) || ReplicateSnapRegex().Match(snapshot) is not { Success: true } m)
            return null;
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var volume = dataset[(dataset.LastIndexOf('/') + 1)..];
        return m.Groups[1].Value == id && volume.Contains($"-{id}-", StringComparison.Ordinal) ? $"{dataset}@{snapshot}" : null;
    }

    /// <summary>"sys-clean MB": journal size kept, bounded from <see cref="SysCleanMinMb" /> to <see cref="SysCleanMaxMb" />, or null.</summary>
    public static string? SysCleanArgument(int megabytes) =>
        megabytes is >= SysCleanMinMb and <= SysCleanMaxMb ? megabytes.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>"qdevice-setup ip": IPv4 of the qnetd, or null.</summary>
    public static string? QDeviceSetupArgument(string? ip) => IsRouteTarget(ip) ? ip : null;

    /// <summary>"sys-usage" also returns the size of /var/lib/vz, of the ISOs and of the local backups (vz, iso, dump).</summary>
    public const int SysUsageTopSince = 53;

    /// <summary>
    ///     Nodes (in alphabetical order) whose script, read or known, is older than <paramref name="minVersion" /> but can update
    ///     itself: the "Update the script" action fixes them. Unknown version or script to paste again: not in the list.
    /// </summary>
    public static IReadOnlyList<string> OutdatedNodes(IReadOnlyDictionary<string, int?> versions, IEnumerable<string> nodes, int minVersion)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(nodes);
        return [.. nodes.Where(n => versions.TryGetValue(n, out var v) && v is { } seen && seen < minVersion && ScriptState(seen) == NodeSshScriptState.SelfUpdate)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Integer value "key=n" of a script output (KB for "sys-usage" and "sys-clean"), or null.</summary>
    public static long? OutputNumber(string? output, string key)
    {
        foreach (var line in (output ?? "").Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith(key + "=", StringComparison.Ordinal)
                && long.TryParse(text[(key.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                return value;
        }

        return null;
    }
}
