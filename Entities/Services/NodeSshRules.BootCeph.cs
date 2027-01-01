using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Readings "boot-facts" (kernels, /boot, EFI partitions read without mounting them), "dmi-memory" (memory modules, without
///     serial numbers), "vhost-facts", "ceph-ok-to-stop" (Ceph says whether daemons can be stopped together); writes "kernel-purge"
///     (old kernels, never the running one, the newest nor the pinned one), "ceph-mds-fail" (active MDS failed over to a standby),
///     "ct-features" (features of a container written by root, allowlist), "ceph-mon-compact" (a monitor's database compacted).
///     Messages in ASCII, without accents even in the comments; a missing or unreadable tool gives "?" or nothing, never a failure
///     (except refusal).
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the seven commands.</summary>
    public const int BootCephSince = 72;

    /// <summary>
    ///     First version (1.0.0-beta.2) whose "kernel-purge" also purges the series packages (proxmox-kernel-X.Y) of the old kernels,
    ///     after an apt simulation: a node with an older script is updated before the purge.
    /// </summary>
    public const int KernelPurgeSeriesSince = NodeScriptVersion.AppBase + 1 * NodeScriptVersion.Major - 1_000 + 2;

    /// <summary>
    ///     Argument of "ceph-ok-to-stop": "osd:1,2", "mon:pve1" or "mds:pve1,pve2"; null if the family is unknown, the list empty or an
    ///     identifier outside the allowed forms (the same as the script).
    /// </summary>
    public static string? CephOkToStopArgument(string kind, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = string.Join(',', ids);
        return kind switch
        {
            "osd" when CephOsdIdsRegex().IsMatch(list) => $"osd:{list}",
            "mon" or "mds" when CephDaemonNamesRegex().IsMatch(list) => $"{kind}:{list}",
            _ => null
        };
    }

    /// <summary>Argument of "ceph-mds-fail" (MDS name) or "ceph-mon-compact" (monitor name), or null if it does not have the allowed form.</summary>
    public static string? CephDaemonArgument(string? name) =>
        name is not null && CephDaemonNameRegex().IsMatch(name) ? name : null;

    /// <summary>
    ///     Argument of "ct-features": "n:features" (allowlist: nesting, keyctl, fuse, mknod, force_rw_sys at 0 or 1, mount=nfs|cifs,
    ///     each key once, 1 to 6 parts) or "n:_" (no feature, featuresLine empty or null); null if invalid.
    /// </summary>
    public static string? CtFeaturesArgument(int vmId, string? featuresLine)
    {
        if (vmId is < 100 or > 999_999_999)
            return null;
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(featuresLine))
            return $"{id}:_";
        var parts = featuresLine.Split(',');
        if (parts.Length > 6 || parts.Any(p => !CtFeaturePartRegex().IsMatch(p)))
            return null;
        return parts.Select(p => p.Split('=')[0]).Distinct(StringComparer.Ordinal).Count() == parts.Length ? $"{id}:{featuresLine}" : null;
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,4})(,(0|[1-9][0-9]{0,4})){0,255}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CephOsdIdsRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}(,[A-Za-z0-9][A-Za-z0-9.-]{0,62}){0,15}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CephDaemonNamesRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CephDaemonNameRegex();

    [GeneratedRegex(@"^((nesting|keyctl|fuse|mknod|force_rw_sys)=[01]|mount=(nfs|cifs)(;(nfs|cifs))?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex CtFeaturePartRegex();
}
