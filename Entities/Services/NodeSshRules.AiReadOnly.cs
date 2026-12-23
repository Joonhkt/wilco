using System.Globalization;

namespace Entities.Services;

/// <summary>
///     "Run" a read command suggested by the AI: "run-readonly &lt;where&gt;,&lt;word&gt;,&lt;word&gt;…" runs again on the node
///     exactly the checks of <see cref="AiCommandRules.ReadOnlyTokens" /> (function <c>ro_check</c>) before running anything: strict
///     allowlist, every word checked, no shell (no eval, no sh -c: the words are passed as is). Where: "host" (the node),
///     "ct&lt;n&gt;" (pct exec in the container), "vm&lt;n&gt;" (qm guest exec, the QEMU agent of the VM). Bounded output (the
///     beginning, the end for dmesg), 20 s at most, then the line "wilco-exit=&lt;code&gt;": the script always answers 0 once the
///     command is accepted (2 remains the refusal). Messages in ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "run-readonly".</summary>
    public const int AiReadOnlySince = 33;

    /// <summary>Markers of the check function in the script (the tests run it alone in a shell).</summary>
    public const string AiCheckBegin = "# ro-check-begin";

    public const string AiCheckEnd = "# ro-check-end";

    /// <summary>Case placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string AiReadOnlyCommands =
        """
        run-readonly) [ ${#arg} -le 400 ] || refuse
            case "$arg" in ''|*[!A-Za-z0-9._/@:=+,-]*|,*|*,|*,,*) refuse ;; esac
            # ro-check-begin
            ro_one() { ro_v=$1; shift; for ro_o in "$@"; do [ "$ro_v" = "$ro_o" ] && return 0; done; return 1; }
            ro_re() { printf '%s' "$1" | grep -Eq "$2"; }
            ro_path() { case "$1" in /*) ;; *) return 1 ;; esac
              [ ${#1} -le 200 ] || return 1
              ro_re "$1" '^/[A-Za-z0-9._/@:+-]*$' || return 1
              case "$1" in *//*) return 1 ;; esac
              case "$1/" in */../*|*/./*) return 1 ;; esac
              return 0; }
            ro_cat() { ro_path "$1" || return 1
              ro_ok=0
              case "$1" in /var/log/*|/proc/cpuinfo|/proc/meminfo|/proc/loadavg|/proc/uptime|/proc/version|/proc/mounts|/proc/diskstats) ro_ok=1 ;; esac
              case "$1" in /proc/partitions|/proc/mdstat|/proc/swaps|/proc/vmstat|/proc/stat|/proc/filesystems|/proc/interrupts|/proc/modules) ro_ok=1 ;; esac
              case "$1" in /proc/cmdline|/proc/pressure/*|/proc/net/dev|/proc/net/route|/proc/net/snmp|/proc/net/bonding/*|/proc/sys/*) ro_ok=1 ;; esac
              case "$1" in /proc/spl/kstat/zfs/*|/etc/hostname|/etc/hosts|/etc/os-release|/etc/debian_version|/etc/lsb-release) ro_ok=1 ;; esac
              case "$1" in /etc/redhat-release|/etc/issue|/etc/timezone|/etc/resolv.conf|/etc/nsswitch.conf|/etc/group) ro_ok=1 ;; esac
              case "$1" in /etc/network/interfaces|/etc/network/interfaces.d/*|/etc/sysconfig/network-scripts/ifcfg-*) ro_ok=1 ;; esac
              case "$1" in /etc/apt/sources.list|/etc/apt/sources.list.d/*|/etc/sysctl.conf|/etc/sysctl.d/*|/etc/modprobe.d/*) ro_ok=1 ;; esac
              case "$1" in /etc/modules|/etc/default/grub|/etc/kernel/cmdline|/etc/systemd/journald.conf|/etc/systemd/timesyncd.conf) ro_ok=1 ;; esac
              case "$1" in /etc/chrony/chrony.conf|/etc/chrony.conf|/etc/ntp.conf|/etc/security/limits.conf|/etc/docker/daemon.json) ro_ok=1 ;; esac
              case "$1" in /etc/ceph/ceph.conf|/etc/corosync/corosync.conf|/etc/pve/storage.cfg|/etc/pve/datacenter.cfg) ro_ok=1 ;; esac
              case "$1" in /etc/pve/corosync.conf|/etc/pve/ceph.conf|/etc/pve/replication.cfg|/etc/pve/jobs.cfg|/etc/pve/vzdump.cron) ro_ok=1 ;; esac
              case "$1" in /etc/pve/.version|/etc/pve/.members|/etc/pve/ha/*|/etc/pve/firewall/*|/etc/pve/nodes/*/host.fw) ro_ok=1 ;; esac
              case "$1" in /etc/pve/sdn/zones.cfg|/etc/pve/sdn/vnets.cfg|/etc/pve/sdn/subnets.cfg) ro_ok=1 ;; esac
              [ $ro_ok -eq 1 ] || return 1
              ro_low=$(printf '%s' "$1" | tr 'A-Z' 'a-z')
              case "$ro_low" in *shadow*|*sudoers*|*/priv/*|*/ssh/*|*/.ssh*|*key*|*secret*|*token*|*passw*|*credential*|*environ*|*kcore*|*kmsg*|*-maint*) return 1 ;; esac
              case "$ro_low" in *psk*|*wireguard*|*wpa_supplicant*|*system-connections*|*openvpn*|*/private*|*debian.cnf*) return 1 ;; esac
              case "$ro_low" in *.pem|*.p12|*.pfx|*/mem) return 1 ;; esac
              return 0; }
            ro_unit() { ro_re "$1" '^[A-Za-z0-9][A-Za-z0-9@._:-]{0,99}$'; }
            ro_check() { ro_where=$1; shift
              [ $# -ge 1 ] || return 1
              for ro_a in "$@"; do ro_re "$ro_a" '^[A-Za-z0-9._/@:=+-]+$' || return 1; done
              ro_tool=$1; shift
              case "$ro_tool" in ceph|qm|pct|pvecm|zpool) [ "$ro_where" = host ] || return 1 ;; esac
              case "$ro_tool" in
                cat) [ $# -eq 1 ] && ro_cat "$1" ;;
                ls) [ $# -le 2 ] || return 1
                  ro_opt=0; ro_pth=0
                  for ro_a in "$@"; do
                    if ro_one "$ro_a" -l -a -la -al -lh -hl -lah -alh -lha -1 -d -ld; then [ $ro_opt -eq 0 ] || return 1; ro_opt=1
                    else [ $ro_pth -eq 0 ] && ro_path "$ro_a" || return 1; ro_pth=1; fi
                  done
                  return 0 ;;
                df) [ $# -eq 0 ] || { [ $# -eq 1 ] && ro_one "$1" -h -hT -Th -T -i -ih -hi; } ;;
                du) [ $# -eq 2 ] && ro_one "$1" -sh -hs -s && ro_path "$2" ;;
                free) [ $# -eq 0 ] || { [ $# -eq 1 ] && ro_one "$1" -h -m -g -k -b; } ;;
                uptime) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -p ]; } ;;
                ip) [ $# -eq 1 ] && ro_one "$1" a addr route ;;
                ss) [ $# -eq 1 ] && ro_one "$1" -tlnp -tulnp -tulpn -ltnp -lntp -tlpn ;;
                lsblk) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -f ]; } ;;
                dmesg) [ $# -eq 0 ] || { [ $# -eq 1 ] && [ "$1" = -T ]; } ;;
                systemctl) [ $# -ge 2 ] && [ $# -le 3 ] && [ "$1" = status ] || return 1
                  shift; ro_u=0; ro_np=0
                  for ro_a in "$@"; do
                    if [ "$ro_a" = --no-pager ]; then [ $ro_np -eq 0 ] || return 1; ro_np=1
                    else [ $ro_u -eq 0 ] && ro_unit "$ro_a" || return 1; ro_u=1; fi
                  done
                  [ $ro_u -eq 1 ] ;;
                journalctl) ro_np=0; ro_n=0; ro_u=0; ro_b=0; ro_k=0; ro_p=0
                  while [ $# -gt 0 ]; do
                    case "$1" in
                      --no-pager) [ $ro_np -eq 0 ] || return 1; ro_np=1 ;;
                      -b) [ $ro_b -eq 0 ] || return 1; ro_b=1 ;;
                      -k) [ $ro_k -eq 0 ] || return 1; ro_k=1 ;;
                      -n) [ $ro_n -eq 0 ] && [ $# -ge 2 ] || return 1; shift
                        ro_re "$1" '^[1-9][0-9]{0,2}$' && [ "$1" -le @MAXLINES@ ] || return 1; ro_n=1 ;;
                      -u) [ $ro_u -eq 0 ] && [ $# -ge 2 ] || return 1; shift; ro_unit "$1" || return 1; ro_u=1 ;;
                      -p) [ $ro_p -eq 0 ] && [ $# -ge 2 ] || return 1; shift
                        ro_one "$1" 0 1 2 3 4 5 6 7 emerg alert crit err warning notice info debug || return 1; ro_p=1 ;;
                      *) return 1 ;;
                    esac
                    shift
                  done
                  [ $ro_np -eq 1 ] && [ $ro_n -eq 1 ] ;;
                ceph) case "$*" in -s|status|health|'health detail'|'osd tree') return 0 ;; *) return 1 ;; esac ;;
                qm|pct) { [ $# -eq 1 ] && [ "$1" = list ]; } || { [ $# -eq 2 ] && ro_one "$1" config status && ro_re "$2" '^[1-9][0-9]{0,8}$'; } ;;
                pvecm) [ $# -eq 1 ] && [ "$1" = status ] ;;
                zpool) [ $# -ge 1 ] && [ "$1" = status ] && { [ $# -eq 1 ] || { [ $# -eq 2 ] && ro_re "$2" '^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$'; }; } ;;
                *) return 1 ;;
              esac
            }
            # ro-check-end
            ro_ifs=$IFS; IFS=,; set -- $arg; IFS=$ro_ifs
            ro_place=$1; ro_vm=
            case "$ro_place" in host) ;; ct[1-9]*|vm[1-9]*) ro_vm=${ro_place#??}; ro_re "$ro_vm" '^[1-9][0-9]{0,8}$' || refuse ;; *) refuse ;; esac
            ro_where=guest; [ "$ro_place" = host ] && ro_where=host
            shift
            ro_check "$ro_where" "$@" || refuse
            ro_rcfile=$(mktemp)
            {
              ro_rc=0
              case "$ro_place" in
                host) LC_ALL=C timeout 20 "$@" </dev/null 2>&1 || ro_rc=$? ;;
                ct*) LC_ALL=C timeout 25 pct exec "$ro_vm" -- "$@" </dev/null 2>&1 || ro_rc=$? ;;
                vm*) LC_ALL=C timeout 30 qm guest exec "$ro_vm" --timeout 20 -- "$@" 2>&1 </dev/null | python3 -c 'import json, sys; raw = sys.stdin.read(); r = json.loads(raw) if raw.lstrip().startswith("{") else None; sys.stdout.write(raw if r is None else r.get("out-data", "") + r.get("err-data", "")); sys.exit(125 if r is None else (int(r.get("exitcode", 0)) if r.get("exited") else 124))' || ro_rc=$? ;;
              esac
              echo "$ro_rc" > "$ro_rcfile"
            } | if [ "$1" = dmesg ]; then tail -c @MAXOUTPUT@; else head -c @MAXOUTPUT@; fi
            printf '\nwilco-exit=%s\n' "$(cat "$ro_rcfile" 2>/dev/null || echo 125)"
            rm -f "$ro_rcfile" ;;
        """;

    /// <summary>Template placed in the script (after the previous ones).</summary>
    private static string AiReadOnlyText() => AiReadOnlyCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@MAXLINES@", AiCommandRules.MaxJournalLines.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MAXOUTPUT@", AiCommandRules.MaxOutput.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
