using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Ceph actions on PGs and pools: "ceph-pg-repair ID" repairs a damaged PG; "ceph-deep-scrub pg:ID" or
///     "ceph-deep-scrub pool:NAME" starts a deep scrub (refused if noscrub or nodeep-scrub is set); "ceph-pool-quota NAME:bytes" sets
///     the size quota of a pool (0: removed); "ceph-pool-quotas" (read only) returns the quota of each pool that has one
///     (<c>quota=NAME:bytes</c>). The script validates the PG identifier, the pool name and the bytes again; everything else is
///     refused. Pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-pg-repair", "ceph-deep-scrub", "ceph-pool-quota" and "ceph-pool-quotas".</summary>
    public const int CephPoolSince = 52;

    /// <summary>Largest accepted size quota (bytes): 1 PiB, beyond that it is a typo.</summary>
    public const long CephPoolQuotaMaxBytes = 1L << 50;

    /// <summary>Case placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string CephPoolCommands =
        """
        ceph-pg-repair) printf '%s' "$arg" | grep -Eq '^[0-9]{1,4}[.][0-9a-f]{1,8}$' || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            ceph_out=$(LC_ALL=C timeout 30 ceph pg repair "$arg" 2>&1) || { echo "cannot repair $arg on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            echo "repair=$arg" ;;
        ceph-deep-scrub) case "$arg" in pg:*) ceph_kind=pg; ceph_target=${arg#pg:} ;; pool:*) ceph_kind=pool; ceph_target=${arg#pool:} ;; *) refuse ;; esac
            if [ "$ceph_kind" = pg ]; then printf '%s' "$ceph_target" | grep -Eq '^[0-9]{1,4}[.][0-9a-f]{1,8}$' || refuse
            else printf '%s' "$ceph_target" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse; fi
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            ceph_flags=$(LC_ALL=C timeout 20 ceph osd dump 2>/dev/null | grep -m1 '^flags' || true)
            case "$ceph_flags" in *nodeep-scrub*) echo "refused: nodeep-scrub is set on $node" >&2; exit 3 ;; *noscrub*) echo "refused: noscrub is set on $node" >&2; exit 3 ;; esac
            if [ "$ceph_kind" = pg ]; then ceph_out=$(LC_ALL=C timeout 30 ceph pg deep-scrub "$ceph_target" 2>&1)
            else ceph_out=$(LC_ALL=C timeout 30 ceph osd pool deep-scrub "$ceph_target" 2>&1); fi || { echo "cannot scrub $ceph_target on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            echo "scrub=$ceph_kind:$ceph_target" ;;
        ceph-pool-quota) ceph_pool=${arg%%:*}
            ceph_bytes=${arg#*:}
            [ "$ceph_pool" != "$arg" ] || refuse
            printf '%s' "$ceph_pool" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse
            case "$ceph_bytes" in ''|*[!0-9]*) refuse ;; esac
            [ ${#ceph_bytes} -le 16 ] && [ "$ceph_bytes" -le @CEPHQUOTAMAX@ ] || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            ceph_out=$(LC_ALL=C timeout 30 ceph osd pool set-quota "$ceph_pool" max_bytes "$ceph_bytes" 2>&1) || { echo "cannot set quota of $ceph_pool on $node: $(printf '%s' "$ceph_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            echo "quota=$ceph_pool:$ceph_bytes" ;;
        ceph-pool-quotas) no_arg
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            ceph_list=$(LC_ALL=C timeout 20 ceph osd pool ls detail 2>/dev/null) || { echo "cannot read pools on $node" >&2; exit 1; }
            echo "quotas-begin"
            printf '%s\n' "$ceph_list" | sed -n "s/^pool [0-9]* '\([^']*\)'.* max_bytes \([0-9][0-9]*\).*/quota=\1:\2/p"
            echo "quotas-end" ;;
        """;

    /// <summary>Templates placed in the script (after the previous ones).</summary>
    private static string CephPoolText() => CephPoolCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@CEPHQUOTAMAX@", CephPoolQuotaMaxBytes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
