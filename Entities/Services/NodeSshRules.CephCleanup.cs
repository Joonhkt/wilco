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

    /// <summary>Cases placed in the script's "case".</summary>
    public const string CephCleanupCommands =
        """
        # Free up space (Ceph). Pools: letters, digits, . _ - (64 at most).
          ceph-space) no_arg
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            echo ceph-space-begin
            set +f
            cs_dirs=$(for cs_dir in /var/lib/ceph/mon/ceph-*; do [ ! -d "$cs_dir/store.db" ] || echo "$cs_dir"; done)
            set -f
            for cs_dir in $cs_dirs; do
              cs_kb=$(LC_ALL=C timeout 60 du -sk "$cs_dir/store.db" 2>/dev/null | awk 'NR == 1 { print $1 }' || true)
              case "$cs_kb" in ''|*[!0-9]*) ;; *) echo "mon-store=${cs_dir##*/ceph-}:$cs_kb" ;; esac
            done
            if [ -d /var/lib/ceph/mon ]; then
              cs_pct=$(LC_ALL=C df -P /var/lib/ceph/mon 2>/dev/null | awk 'NR == 2 { sub("%", "", $5); print $5 }' || true)
              case "$cs_pct" in ''|*[!0-9]*) ;; *) echo "mon-disk=$cs_pct" ;; esac
            fi
            cs_j=$(LC_ALL=C timeout 30 du -sk /var/log/journal 2>/dev/null | awk 'NR == 1 { print $1 }' || true)
            case "$cs_j" in ''|*[!0-9]*) ;; *) echo "journal=$cs_j" ;; esac
            cs_bal=$(LC_ALL=C timeout 20 ceph balancer status 2>/dev/null | tr -d ' \n' || true)
            cs_mode=$(printf '%s' "$cs_bal" | sed -n 's/.*"mode":"\([a-z-]*\)".*/\1/p')
            case "$cs_bal" in *'"active":true'*) cs_on=1 ;; *) cs_on=0 ;; esac
            [ -z "$cs_mode" ] || echo "balancer=$cs_mode:$cs_on"
            for cs_pool in $(LC_ALL=C timeout 20 ceph osd pool ls 2>/dev/null || true); do
              printf '%s' "$cs_pool" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || continue
              LC_ALL=C timeout 20 ceph osd pool application get "$cs_pool" rbd >/dev/null 2>&1 || continue
              cs_n=$(LC_ALL=C timeout 30 rbd trash ls --pool "$cs_pool" 2>/dev/null | grep -c . || true)
              echo "trash=$cs_pool:${cs_n:-0}"
            done
            echo ceph-space-end ;;
          ceph-trash-purge) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}$' || refuse
            command -v rbd >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            ct_before=$(LC_ALL=C timeout 30 rbd trash ls --pool "$arg" 2>/dev/null | grep -c . || true)
            ct_out=$(LC_ALL=C timeout 1800 rbd trash purge --pool "$arg" 2>&1) || { echo "cannot purge trash of $arg on $node: $(printf '%s' "$ct_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            ct_after=$(LC_ALL=C timeout 30 rbd trash ls --pool "$arg" 2>/dev/null | grep -c . || true)
            echo "trash-before=${ct_before:-0}"
            echo "trash-after=${ct_after:-0}" ;;
          ceph-balancer-upmap) no_arg
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            cb_cc=$(LC_ALL=C timeout 20 ceph osd get-require-min-compat-client 2>/dev/null || true)
            case "$cb_cc" in ''|firefly|hammer|jewel|kraken) echo "refused: require-min-compat-client is ${cb_cc:-unknown}, upmap needs luminous" >&2; exit 3 ;; esac
            LC_ALL=C timeout 30 ceph balancer mode upmap >/dev/null 2>&1 || { echo "cannot set balancer mode upmap on $node" >&2; exit 1; }
            LC_ALL=C timeout 30 ceph balancer on >/dev/null 2>&1 || { echo "cannot turn the balancer on on $node" >&2; exit 1; }
            echo "balancer=upmap:1" ;;
        """;

    /// <summary>Template placed in the script.</summary>
    private static string WithCephCleanup(string script) =>
        script.Replace("@CEPHCLEANUPCOMMANDS@", CephCleanupCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
}
