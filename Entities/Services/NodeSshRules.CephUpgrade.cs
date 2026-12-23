namespace Entities.Services;

/// <summary>
///     Align Ceph versions: "ceph-upgrade" updates only the Ceph packages already installed on the node, without stopping or
///     restarting the services (the application then restarts them one by one, see <see cref="CephAlignRules" />). No argument;
///     everything sent to the node is pure ASCII. Like "upgrade", apt runs in a detached systemd unit: a lost connection does not
///     stop it.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-upgrade" (28, still to be installed: its number has not changed).</summary>
    public const int CephUpgradeSince = 28;

    /// <summary>Systemd unit of "ceph-upgrade".</summary>
    public const string CephUpgradeUnit = "wilco-ceph-upgrade.service";

    /// <summary>
    ///     Case placed in the script's "case". Packages: the installed Ceph ones (dpkg-query), never a new one; nothing installed:
    ///     code 3. Modified configuration files kept, without prompting. Output followed until the end of the unit, its real outcome
    ///     returned. Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string CephUpgradeCommands =
        """
        ceph-upgrade) no_arg
            ceph_pkgs=$(dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'ceph' 'ceph-*' 'libcephfs*' 'librados*' 'libradosstriper*' 'librbd*' 'librgw*' 'python3-ceph*' 'python3-cephfs' 'python3-rados' 'python3-rbd' 'python3-rgw' 2>/dev/null | awk '$1 == "ii" { print $2 }' | sort -u | tr '\n' ' ')
            [ -n "$ceph_pkgs" ] || { echo "no ceph package installed on $node" >&2; exit 3; }
            ceph_unit=@CEPHUNIT@
            journalctl -f -n 0 -o cat -u "$ceph_unit" &
            follow=$!
            status=0
            if systemctl is-active --quiet "$ceph_unit"; then
              echo "ceph upgrade already running: waiting for its end"
              while systemctl is-active --quiet "$ceph_unit"; do sleep 2; done
              if systemctl is-failed --quiet "$ceph_unit"; then status=1; fi
            else
              systemctl reset-failed "$ceph_unit" >/dev/null 2>&1 || true
              systemd-run --unit="$ceph_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive \
                sh -c "apt-get update && apt-get -y -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install --only-upgrade $ceph_pkgs" || status=$?
            fi
            sleep 1
            kill "$follow" 2>/dev/null || true
            [ "$status" -eq 0 ] || { echo "ceph upgrade failed (code $status): journalctl -u $ceph_unit" >&2; exit "$status"; } ;;
        """;

    /// <summary>Templates of "ceph-upgrade" placed in the script.</summary>
    private static string WithCephUpgrade(string script) => script
        .Replace("@CEPHCOMMANDS@", CephUpgradeCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@CEPHUNIT@", CephUpgradeUnit, StringComparison.Ordinal);
}
