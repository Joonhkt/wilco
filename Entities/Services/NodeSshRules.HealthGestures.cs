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

    /// <summary>Check functions placed before the script's "case".</summary>
    public const string HealthFunctions =
        """
        hx_tok() { [ -n "$1" ] && [ ${#1} -le "$2" ] || refuse; case "$1" in *[!A-Za-z0-9_.:-]*|[!A-Za-z0-9]*) refuse ;; esac; }
        hx_pool() { hx_tok "$1" 64; case "$1" in [!A-Za-z]*|*:*) refuse ;; esac; zpool list -H -o name "$1" >/dev/null 2>&1 || { echo "no zfs pool $1 on $node" >&2; exit 3; }; }
        hx_byid() { case "$1" in /dev/disk/by-id/*) hx_tok "${1#/dev/disk/by-id/}" 128 ;; *) refuse ;; esac; [ -b "$1" ] || { echo "no disk $1 on $node" >&2; exit 3; }; }
        hx_lv() { [ -n "$1" ] && [ ${#1} -le 64 ] || refuse; case "$1" in *[!A-Za-z0-9_.+-]*|[!A-Za-z0-9]*) refuse ;; esac; }
        hx_free() { df -Pk / | awk 'NR==2 {print $4}'; }
        hx_kb() { if [ -d "$1" ]; then du -sk "$1" 2>/dev/null | awk '{print $1}'; else echo 0; fi; }
        """;

    /// <summary>Cases placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string HealthCommands =
        """
        corosync-restart) no_arg; systemctl restart corosync; echo restarted=corosync ;;
        qdevice-restart) no_arg
            systemctl cat corosync-qdevice.service >/dev/null 2>&1 || { echo "corosync-qdevice not installed on $node" >&2; exit 3; }
            systemctl restart corosync-qdevice; echo restarted=corosync-qdevice ;;
        qdevice-install) no_arg
            if dpkg-query -W -f='${Status}' corosync-qdevice 2>/dev/null | grep -q 'ok installed'; then echo qdevice=present
            else apt-get install -y corosync-qdevice >/dev/null; echo qdevice=installed; fi ;;
        qdevice-setup) ipv4 "$arg" || refuse
            command -v corosync-qdevice >/dev/null 2>&1 || { echo "corosync-qdevice not installed on $node" >&2; exit 3; }
            pvecm qdevice setup "$arg" </dev/null; echo "qdevice=$arg" ;;
        zpool-offline) case "$arg" in *,*,*|*,) refuse ;; *,*) ;; *) refuse ;; esac
            hx_pool "${arg%%,*}"; hx_tok "${arg#*,}" 128
            zpool offline "${arg%%,*}" "${arg#*,}"; echo "offline=${arg#*,}" ;;
        zpool-replace) case "$arg" in *,*,*,*) refuse ;; *,*,*) ;; *) refuse ;; esac
            hx_pool "${arg%%,*}"; zr_rest=${arg#*,}; hx_tok "${zr_rest%%,*}" 128; hx_byid "${zr_rest#*,}"
            zpool replace "${arg%%,*}" "${zr_rest%%,*}" "${zr_rest#*,}"; echo "replacing=${zr_rest#*,}" ;;
        zpool-clear) hx_pool "$arg"; zpool clear "$arg"; echo "cleared=$arg" ;;
        zpool-scrub) hx_pool "$arg"; zpool scrub "$arg"; echo "scrub=$arg" ;;
        lvthin-meta) case "$arg" in */*/*|*,*,*) refuse ;; */*,*) ;; *) refuse ;; esac
            lt_lv=${arg%%,*}; lt_mb=${arg#*,}
            hx_lv "${lt_lv%%/*}"; hx_lv "${lt_lv#*/}"
            case "$lt_mb" in ''|*[!0-9]*|0*) refuse ;; esac
            [ ${#lt_mb} -le 5 ] && [ "$lt_mb" -le @LTMAX@ ] || refuse
            lt_attr=$(lvs --noheadings -o lv_attr "$lt_lv" 2>/dev/null | tr -d ' ') || true
            case "$lt_attr" in t*) ;; *) echo "no thin pool $lt_lv on $node" >&2; exit 3 ;; esac
            lvextend --poolmetadatasize "+${lt_mb}m" "$lt_lv" >/dev/null; echo "grown=$lt_mb" ;;
        smart-test) case "$arg" in /dev/disk/by-id/*) hx_byid "$arg" ;;
              /dev/sd[a-z]|/dev/sd[a-z][a-z]|/dev/vd[a-z]|/dev/vd[a-z][a-z]|/dev/nvme[0-9]n[0-9]|/dev/nvme[0-9]n[0-9][0-9]|/dev/nvme[0-9][0-9]n[0-9]|/dev/nvme[0-9][0-9]n[0-9][0-9]) [ -b "$arg" ] || { echo "no disk $arg on $node" >&2; exit 3; } ;; *) refuse ;; esac
            command -v smartctl >/dev/null 2>&1 || { echo "smartctl missing on $node" >&2; exit 3; }
            smartctl -t long "$arg" >/dev/null; echo "started=smart" ;;
        pbs-probe) [ -n "$arg" ] && [ ${#arg} -le 253 ] || refuse
            case "$arg" in *[!A-Za-z0-9.-]*|[!A-Za-z0-9]*|*.|*..*) refuse ;; esac
            if LC_ALL=C ping -c 2 -i 0.3 -W 2 -q "$arg" >/dev/null 2>&1; then echo reach=1; else echo reach=0; fi
            pp_fp=$(timeout 10 openssl s_client -connect "$arg:8007" </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256 2>/dev/null | sed -n 's/^.*=//p') || true
            if [ -n "$pp_fp" ]; then echo port=1; echo "fingerprint=$pp_fp"; else echo port=0; fi ;;
        replicate-snap-del) case "$arg" in *@*@*) refuse ;; */*@__replicate_*__) ;; *) refuse ;; esac
            rs_ds=${arg%@*}; rs_snap=${arg#*@}
            hx_pool "${rs_ds%%/*}"
            case "$rs_ds" in *//*|*/) refuse ;; esac
            case "$rs_ds" in *[!A-Za-z0-9_.:/-]*) refuse ;; esac
            rs_id=${rs_snap#__replicate_}; rs_id=${rs_id%%-*}
            case "$rs_id" in ''|*[!0-9]*|0*) refuse ;; esac
            case "$rs_snap" in *[!A-Za-z0-9_-]*) refuse ;; esac
            case "${rs_ds##*/}" in *-"$rs_id"-*) ;; *) refuse ;; esac
            [ "$(zfs list -H -t snapshot -o name "$arg" 2>/dev/null)" = "$arg" ] || { echo "no snapshot $arg on $node" >&2; exit 3; }
            zfs destroy "$arg"; echo "destroyed=$arg" ;;
        sys-usage) no_arg
            echo "journal=$(hx_kb /var/log/journal)"; echo "apt=$(hx_kb /var/cache/apt/archives)"; echo "free=$(hx_free)"
            echo "vz=$(hx_kb /var/lib/vz)"; echo "iso=$(hx_kb /var/lib/vz/template/iso)"; echo "dump=$(hx_kb /var/lib/vz/dump)" ;;
        sys-clean) case "$arg" in ''|*[!0-9]*|0*) refuse ;; esac
            [ ${#arg} -le 4 ] && [ "$arg" -ge @SCMIN@ ] && [ "$arg" -le @SCMAX@ ] || refuse
            sc_before=$(hx_free)
            journalctl --vacuum-size="${arg}M" >/dev/null 2>&1 || true
            apt-get clean
            apt-get -y autoremove --purge >/dev/null
            if command -v proxmox-boot-tool >/dev/null 2>&1; then proxmox-boot-tool refresh >/dev/null 2>&1 || echo "proxmox-boot-tool refresh failed on $node" >&2; fi
            echo "freed=$(( $(hx_free) - sc_before ))" ;;
        """;

    /// <summary>Templates placed in the script.</summary>
    private static string WithHealthGestures(string script) => script
        .Replace("@HEALTHFUNCTIONS@", HealthFunctions.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@HEALTHCOMMANDS@", (HealthCommands.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n" + QDeviceHostText())
            .Replace("@LTMAX@", LvThinMetaMaxMb.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@SCMIN@", SysCleanMinMb.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@SCMAX@", SysCleanMaxMb.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("\n", "\n  ", StringComparison.Ordinal), StringComparison.Ordinal);
}
