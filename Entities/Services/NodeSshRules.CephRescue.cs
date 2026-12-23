namespace Entities.Services;

/// <summary>
///     First-level Ceph troubleshooting: three commands on a Ceph service of the node (osd.N, mon.node, mgr.node,
///     mds.name). "ceph-diag" reads, without changing anything, its systemd state (ActiveState, SubState, Result) and the last 20
///     lines of its journal; the output is read with <see cref="CephRescueRules.Parse" />. "ceph-reset" lifts the systemd block
///     (reset-failed, nothing else). "ceph-unblock" does reset-failed then restarts the service (restart: it starts a stopped
///     service and restarts a monitor out of quorum). The service name is checked by the script. Ceph consistency check:
///     "ceph-layout" (read only) lists the folders of /var/lib/ceph and the running services; "ceph-dir-clean" sets aside the folder
///     of a monitor or manager that is not running; "ceph-conf-write" replaces ceph.conf with the text received on standard input,
///     the old one kept on the node. Everything sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-diag", "ceph-reset" and "ceph-unblock" (30: 29 does not have "ceph-layout", "ceph-dir-clean" or "ceph-conf-write").</summary>
    public const int CephRescueSince = 30;

    /// <summary>Journal read by "ceph-diag": maximum lines (bound of the script).</summary>
    public const int CephDiagJournalLines = 20;

    /// <summary>
    ///     Case placed in the script's "case". The service name is checked before anything by ceph_service_arg (osd.N without a
    ///     leading zero, mon, mgr or mds with a node name), the unit follows from it. Bounded delays. Messages in ASCII, without accents
    ///     even in the comments.
    /// </summary>
    public const string CephRescueCommands =
        """
        ceph-diag) ceph_service_arg
            echo "unit=$ceph_unit"
            LC_ALL=C timeout 10 systemctl show "$ceph_unit" -p ActiveState -p SubState -p Result 2>/dev/null || true
            echo "journal-begin"
            LC_ALL=C timeout 15 journalctl -u "$ceph_unit" -n @CEPHDIAGLINES@ --no-pager -o short 2>/dev/null || true
            echo "journal-end" ;;
        ceph-reset) ceph_service_arg
            systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
            echo "reset=$ceph_unit" ;;
        ceph-unblock) ceph_service_arg
            systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
            timeout 120 systemctl restart "$ceph_unit" || { echo "restart of $ceph_unit failed: journalctl -u $ceph_unit" >&2; exit 1; }
            echo "unblock=$ceph_unit" ;;
        ceph-layout) no_arg
            set +f
            for ceph_kind in mon mgr osd; do
              for ceph_dir in /var/lib/ceph/$ceph_kind/ceph-*; do
                [ -d "$ceph_dir" ] || continue
                ceph_id=${ceph_dir##*/ceph-}
                case "$ceph_id" in ''|*[!A-Za-z0-9.-]*) continue ;; esac
                echo "dir=$ceph_kind.$ceph_id"
                if systemctl is-active --quiet "ceph-$ceph_kind@$ceph_id.service"; then echo "active=$ceph_kind.$ceph_id"; fi
              done
            done
            set -f
            echo "layout-end" ;;
        ceph-dir-clean) ceph_service_arg
            case "$arg" in mon.*|mgr.*) ;; *) refuse ;; esac
            ceph_kind=${arg%%.*}
            ceph_dir="/var/lib/ceph/$ceph_kind/ceph-${arg#*.}"
            [ -d "$ceph_dir" ] || { echo "absent=$arg"; exit 0; }
            if systemctl is-active --quiet "$ceph_unit"; then echo "$arg runs on $node: nothing moved" >&2; exit 3; fi
            mkdir -p /var/lib/ceph/wilco-aside && mv -- "$ceph_dir" "/var/lib/ceph/wilco-aside/$ceph_kind-${arg#*.}-$(date +%s)" || { echo "cannot move $ceph_dir" >&2; exit 1; }
            echo "aside=$arg" ;;
        ceph-conf-write) no_arg
            ceph_conf=/etc/pve/ceph.conf
            [ -f "$ceph_conf" ] || { echo "no ceph.conf on $node" >&2; exit 3; }
            ceph_new=$(mktemp) || exit 1
            cat > "$ceph_new"
            if [ ! -s "$ceph_new" ] || [ "$(wc -c < "$ceph_new")" -gt 65536 ] || ! grep -q '^\[global\]' "$ceph_new"; then rm -f -- "$ceph_new"; echo "refused: not a ceph.conf" >&2; exit 3; fi
            ceph_save="/var/lib/ceph/wilco-ceph.conf.$(date +%s)"
            cp -p -- "$ceph_conf" "$ceph_save" || { rm -f -- "$ceph_new"; echo "cannot save ceph.conf" >&2; exit 1; }
            cat "$ceph_new" > "$ceph_conf" || { rm -f -- "$ceph_new"; echo "cannot write ceph.conf" >&2; exit 1; }
            rm -f -- "$ceph_new"
            echo "saved=$ceph_save"
            echo "written=$ceph_conf" ;;
        """;

    /// <summary>Templates placed in the script.</summary>
    private static string WithCephRescue(string script) => script
        .Replace("@RESCUECOMMANDS@", (CephRescueCommands.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n" + CephCrashText() + "\n" + CephMuteText() + "\n" + CephEventsText() + "\n" + CephPoolText() + "\n" + AiReadOnlyText()).Replace("\n", "\n          ", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@CEPHDIAGLINES@", CephDiagJournalLines.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
