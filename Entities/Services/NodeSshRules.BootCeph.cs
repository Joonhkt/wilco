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

    /// <summary>Systemd unit of "kernel-purge".</summary>
    public const string KernelPurgeUnit = "wilco-kernel-purge.service";

    /// <summary>Cases placed in the script's "case".</summary>
    public const string BootCephCommands =
        """
        # Reads: boot-facts, dmi-memory, vhost-facts, ceph-ok-to-stop; writes:
          # kernel-purge, ceph-mds-fail, ct-features. An unreadable part gives ? or nothing, never a failure (except refuse).
          boot-facts) no_arg
            bf_run=$(uname -r 2>/dev/null || true)
            echo "running=${bf_run:-?}"
            if [ -d /sys/firmware/efi ]; then bf_efi=1; else bf_efi=0; fi
            echo "efi=$bf_efi"
            LC_ALL=C timeout 10 df -Pk /boot 2>/dev/null | awk 'NR == 2 { print "boot-free=" $4; print "boot-total=" $2; f = 1 } END { if (!f) { print "boot-free=?"; print "boot-total=?" } }' || true
            bf_mnt=$(LC_ALL=C timeout 10 df -P /boot 2>/dev/null | awk 'NR == 2 { print $6 }' || true)
            if [ "$bf_mnt" = /boot ]; then echo boot-own=1; else echo boot-own=0; fi
            LC_ALL=C timeout 20 dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'proxmox-kernel-*-pve*' 'pve-kernel-*-pve*' 2>/dev/null | awk '$1 ~ /^i/ { print "kernel=" $2 }' || true
            bf_new=$(LC_ALL=C timeout 10 find /boot -maxdepth 1 -name 'vmlinuz-*-pve' 2>/dev/null | sed 's|.*/vmlinuz-||' | sort -V | tail -n 1 || true)
            bf_size=0
            if [ -n "$bf_new" ]; then
              bf_size=$(LC_ALL=C timeout 10 du -k "/boot/vmlinuz-$bf_new" "/boot/initrd.img-$bf_new" 2>/dev/null | awk '{ s += $1 } END { print s + 0 }' || true)
            fi
            echo "kernel-size=${bf_size:-0}"
            # Pins of proxmox-boot-tool, read like kernel-purge: pin=<version> (kept by the purge), pin=? if unreadable.
            for bf_f in /etc/kernel/proxmox-boot-pin /etc/kernel/next-boot-pin; do
              [ -e "$bf_f" ] || continue
              bf_pin=$(awk '{ sub(/#.*/, ""); gsub(/^[ \t]+|[ \t]+$/, "") } $0 != "" { print; exit }' "$bf_f" 2>/dev/null) && [ -f "$bf_f" ] || bf_pin='?'
              case "$bf_pin" in '') continue ;; *[!A-Za-z0-9.+~-]*) bf_pin='?' ;; esac
              echo "pin=$bf_pin"
            done
            if command -v proxmox-boot-tool >/dev/null 2>&1 && [ -s /etc/kernel/proxmox-boot-uuids ]; then echo pbt=1; else echo pbt=0; fi
            bf_uuids=$(cat /etc/kernel/proxmox-boot-uuids 2>/dev/null || true)
            # FAT32 read without mounting it: bytes per sector (11), sectors per cluster (13), FSInfo sector (48), signature (484), free clusters (488).
            bf_u() { LC_ALL=C timeout 5 dd if="$1" bs=1 skip="$2" count="$3" 2>/dev/null | od -An -tu"$3" | tr -d ' \n' || true; }
            LC_ALL=C timeout 10 lsblk -bnPo PATH,PARTTYPE,UUID,SIZE,MOUNTPOINT 2>/dev/null \
              | awk -F'"' 'tolower($4) == "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" { print $2, ($6 == "" ? "-" : $6), ($8 == "" ? 0 : $8), ($10 == "" ? "-" : $10) }' \
              | while read -r bf_dev bf_uuid bf_bytes bf_mp; do
              [ -n "$bf_dev" ] || continue
              case "$bf_bytes" in ''|*[!0-9]*) bf_total='?' ;; *) bf_total=$((bf_bytes / 1024)) ;; esac
              bf_free='?'
              if [ "$bf_mp" != - ]; then
                bf_free=$(LC_ALL=C timeout 10 df -Pk "$bf_mp" 2>/dev/null | awk 'NR == 2 { print $4 }' || true)
                case "$bf_free" in ''|*[!0-9]*) bf_free='?' ;; esac
              else
                bf_bps=$(bf_u "$bf_dev" 11 2)
                bf_spc=$(bf_u "$bf_dev" 13 1)
                bf_fsi=$(bf_u "$bf_dev" 48 2)
                case "$bf_bps:$bf_spc:$bf_fsi" in
                  512:*|1024:*|2048:*|4096:*)
                    case "$bf_spc:$bf_fsi" in
                      *[!0-9:]*|:*|*:|0:*|*:0) ;;
                      *)
                        bf_sig=$(bf_u "$bf_dev" $((bf_fsi * bf_bps + 484)) 4)
                        bf_fc=$(bf_u "$bf_dev" $((bf_fsi * bf_bps + 488)) 4)
                        if [ "$bf_sig" = 1631679090 ]; then
                          case "$bf_fc" in ''|*[!0-9]*|4294967295) ;; *) bf_free=$((bf_fc * bf_spc * bf_bps / 1024)) ;; esac
                        fi ;;
                    esac ;;
                esac
              fi
              bf_tr=0
              if [ "$bf_uuid" != - ] && printf '%s\n' "$bf_uuids" | grep -qixF -- "$bf_uuid"; then bf_tr=1; fi
              echo "esp=$bf_dev uuid=$bf_uuid total=$bf_total free=$bf_free mounted=$bf_mp tracked=$bf_tr"
            done || true
            if [ "$bf_efi" = 1 ] && command -v efibootmgr >/dev/null 2>&1; then
              echo efibootmgr-begin
              LC_ALL=C timeout 10 efibootmgr 2>/dev/null | head -n 40 || true
              echo efibootmgr-end
            fi
            @ZFSARCFACTS@
            echo boot-facts-end ;;
          # Purge of the old kernels: never the running one, the most recent one or the one pinned by proxmox-boot-tool
          # (kernel pin, and pin of the next boot: files read by "kernel list"); unreadable pin = nothing purged, reason on stderr.
          # List: each installed kernel package of a version that is not kept, plus each series package (proxmox-kernel-X.Y) whose series
          # is not the one of any kept version (on a node upgraded from series to series, it holds its kernel: autoremove offers nothing).
          # Required: a package of the list that an installed package outside the list depends on (Depends, Pre-Depends, each alternative) stays
          # (proxmox-default-kernel keeps the package of its series, a series package keeps its kernel): "kept=" line, the rest goes.
          # Guard: apt-get -s -y purge of the list; if apt would remove or install another package, would remove nothing, or the simulation
          # fails = nothing purged, reason on stderr. Then apt-get purge of the list only, detached like upgrade.
          kernel-purge) no_arg
            kp_pkgs() { LC_ALL=C timeout 30 dpkg-query -W -f='${db:Status-Abbrev} ${Package}\n' 'proxmox-kernel-*' 'pve-kernel-*' 2>/dev/null | awk '$1 ~ /^i/ { print $2 }' || true; }
            kp_list() { kp_pkgs | grep -E '^(proxmox|pve)-kernel-[0-9][A-Za-z0-9.+~-]*-pve(-signed)?$' || true; }
            kp_metas() { kp_pkgs | grep -E '^(proxmox|pve)-kernel-[0-9]+\.[0-9]+$' || true; }
            kp_ver() { sed -e 's/^proxmox-kernel-//' -e 's/^pve-kernel-//' -e 's/-signed$//'; }
            kp_ser() { sed -n 's/^\([0-9][0-9]*\.[0-9][0-9]*\).*/\1/p'; }
            kp_all=$(kp_list)
            kp_run=$(uname -r 2>/dev/null || true)
            [ -n "$kp_run" ] || { echo "running kernel unreadable on $node" >&2; exit 3; }
            kp_pins=''
            for kp_f in /etc/kernel/proxmox-boot-pin /etc/kernel/next-boot-pin; do
              [ -e "$kp_f" ] || continue
              kp_pin=$(awk '{ sub(/#.*/, ""); gsub(/^[ \t]+|[ \t]+$/, "") } $0 != "" { print; exit }' "$kp_f" 2>/dev/null) && [ -f "$kp_f" ] \
                || { echo "kernel pin unreadable on $node ($kp_f): nothing purged" >&2; exit 3; }
              case "$kp_pin" in *[!A-Za-z0-9.+~-]*) echo "kernel pin unreadable on $node ($kp_f): nothing purged" >&2; exit 3 ;; esac
              kp_pins="$kp_pins $kp_pin"
            done
            kp_keep() { [ "$1" = "$kp_run" ] || [ "$1" = "$kp_newv" ] || case "$kp_pins " in *" $1 "*) true ;; *) false ;; esac; }
            kp_newv=$(printf '%s\n' "$kp_all" | kp_ver | sort -V | tail -n 1)
            kp_kser=''
            for kp_v in $kp_run $kp_newv $kp_pins; do kp_kser="$kp_kser $(printf '%s\n' "$kp_v" | kp_ser)"; done
            kp_rm=''
            for kp_p in $kp_all; do
              kp_v=$(printf '%s\n' "$kp_p" | kp_ver)
              if kp_keep "$kp_v"; then continue; fi
              case "$kp_p" in *[!A-Za-z0-9.+~-]*) continue ;; esac
              case " $kp_rm " in *" $kp_p "*) continue ;; esac
              kp_rm="$kp_rm $kp_p"
            done
            for kp_p in $(kp_metas); do
              case "$kp_p" in *[!A-Za-z0-9.+~-]*) continue ;; esac
              case "$kp_kser " in *" ${kp_p##*-} "*) continue ;; esac
              case " $kp_rm " in *" $kp_p "*) continue ;; esac
              kp_rm="$kp_rm $kp_p"
            done
            kp_deps=$(LC_ALL=C timeout 30 dpkg-query -W -f='${db:Status-Abbrev}\t${Package}\t${Pre-Depends}, ${Depends}\n' 2>/dev/null | awk -F'\t' '$1 ~ /^i/ { print $2 "\t" $3 }' || true)
            while [ -n "$kp_rm" ]; do
              kp_req=$(printf '%s\n' "$kp_deps" | awk -F'\t' -v rm="$kp_rm " '
                index(rm, " " $1 " ") { next }
                { n = split($2, d, /[,|]/)
                  for (i = 1; i <= n; i++) {
                    p = d[i]; sub(/\(.*/, "", p); sub(/:.*/, "", p); gsub(/[ \t]/, "", p)
                    if (p == "") continue
                    b = p; sub(/-signed$/, "", b)
                    if (index(rm, " " p " ")) print p
                    if (index(rm, " " b " ")) print b
                    if (index(rm, " " b "-signed ")) print b "-signed"
                  } }' | sort -u | tr '\n' ' ')
              [ -n "$kp_req" ] || break
              kp_new=''
              for kp_p in $kp_rm; do
                case " $kp_req" in *" $kp_p "*) echo "kept=$kp_p (required by an installed package)" ;; *) kp_new="$kp_new $kp_p" ;; esac
              done
              kp_rm=$kp_new
            done
            if [ -n "$kp_rm" ]; then
              kp_sim=$(LC_ALL=C timeout 120 apt-get -s -y purge $kp_rm 2>&1) \
                || { echo "kernel purge refused: apt simulation failed on $node" >&2; printf '%s\n' "$kp_sim" | tail -n 20 >&2; exit 3; }
              kp_extra=''
              kp_add=''
              kp_seen=0
              for kp_p in $(printf '%s\n' "$kp_sim" | awk '$1 == "Remv" || $1 == "Purg" { sub(/:.*/, "", $2); print $2 } $1 == "Inst" { sub(/:.*/, "", $2); print "+" $2 }'); do
                case "$kp_p" in +*) kp_add="$kp_add ${kp_p#+}"; continue ;; esac
                case " $kp_rm " in *" $kp_p "*) kp_seen=$((kp_seen + 1)) ;; *) kp_extra="$kp_extra $kp_p" ;; esac
              done
              [ -z "$kp_extra" ] || { echo "kernel purge refused: apt would also remove$kp_extra" >&2; exit 3; }
              [ -z "$kp_add" ] || { echo "kernel purge refused: apt would install$kp_add" >&2; exit 3; }
              [ "$kp_seen" -gt 0 ] || { echo "kernel purge refused: apt simulation lists no removal on $node" >&2; printf '%s\n' "$kp_sim" | tail -n 20 >&2; exit 3; }
            fi
            for kp_p in $kp_all; do
              kp_v=$(printf '%s\n' "$kp_p" | kp_ver)
              if kp_keep "$kp_v"; then LC_ALL=C timeout 60 apt-mark manual "$kp_p" >/dev/null 2>&1 || true; fi
            done
            if [ -z "$kp_rm" ]; then
              echo purged=0
            else
              kp_unit=@KPUNIT@
              journalctl -f -n 0 -o cat -u "$kp_unit" &
              kp_follow=$!
              kp_status=0
              if systemctl is-active --quiet "$kp_unit"; then
                echo "kernel purge already running: waiting for its end"
                while systemctl is-active --quiet "$kp_unit"; do sleep 2; done
                if systemctl is-failed --quiet "$kp_unit"; then kp_status=1; fi
              else
                systemctl reset-failed "$kp_unit" >/dev/null 2>&1 || true
                systemd-run --unit="$kp_unit" --wait --quiet --setenv=DEBIAN_FRONTEND=noninteractive \
                  sh -c "apt-get -y purge$kp_rm && if command -v proxmox-boot-tool >/dev/null 2>&1; then proxmox-boot-tool refresh || echo 'proxmox-boot-tool refresh failed' >&2; fi" || kp_status=$?
              fi
              sleep 1
              kill "$kp_follow" 2>/dev/null || true
              [ "$kp_status" -eq 0 ] || { echo "kernel purge failed (code $kp_status): journalctl -u $kp_unit" >&2; exit "$kp_status"; }
              kp_after=" $(kp_pkgs | tr '\n' ' ') "
              kp_n=0
              for kp_p in $kp_rm; do
                case "$kp_after" in *" $kp_p "*) continue ;; esac
                echo "removed=$kp_p"
                case "$kp_p" in *-pve|*-pve-signed) kp_n=$((kp_n + 1)) ;; esac
              done
              echo "purged=$kp_n"
            fi
            echo "kernels-left=$(kp_list | grep -c . || true)"
            LC_ALL=C timeout 10 df -Pk /boot 2>/dev/null | awk 'NR == 2 { print "boot-free=" $4; f = 1 } END { if (!f) print "boot-free=?" }' || true ;;
          # Memory modules (slot, size, type, speed); serial numbers never returned.
          dmi-memory) no_arg
            command -v dmidecode >/dev/null 2>&1 || { echo "dmidecode missing on $node" >&2; exit 3; }
            echo dmi-begin
            LC_ALL=C timeout 15 dmidecode -t memory 2>/dev/null | grep -E '^(Memory Device|Physical Memory Array)$|^[[:space:]]+(Size|Locator|Bank Locator|Type|Speed|Configured Memory Speed|Number Of Devices|Form Factor):' | head -n 2000 || true
            echo dmi-end ;;
          vhost-facts) no_arg
            if [ -r /sys/module/vhost/parameters/max_mem_regions ]; then
              echo "max-mem-regions=$(tr -cd '0-9' < /sys/module/vhost/parameters/max_mem_regions)"
            else
              echo vhost-loaded=0
            fi
            if LC_ALL=C timeout 10 grep -rqs '^options[[:space:]]\{1,\}vhost[[:space:]].*max_mem_regions' /etc/modprobe.d; then echo configured=1; else echo configured=0; fi ;;
          # Ceph says whether these daemons can stop TOGETHER; an unreadable answer is never ok (exit 1).
          ceph-ok-to-stop) case "$arg" in
              osd:*) co_kind=osd; co_ids=${arg#osd:}
                printf '%s\n' "$co_ids" | grep -Eqx '(0|[1-9][0-9]{0,4})(,(0|[1-9][0-9]{0,4})){0,255}' || refuse ;;
              mon:*|mds:*) co_kind=${arg%%:*}; co_ids=${arg#*:}
                printf '%s\n' "$co_ids" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}(,[A-Za-z0-9][A-Za-z0-9.-]{0,62}){0,15}' || refuse ;;
              *) refuse ;;
            esac
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            co_list=$(printf '%s' "$co_ids" | tr ',' ' ')
            set +e
            co_out=$(LC_ALL=C timeout 30 ceph "$co_kind" ok-to-stop $co_list 2>&1)
            co_rc=$?
            set -e
            if [ "$co_rc" -eq 0 ]; then
              co_ok=1
            elif [ "$co_rc" -eq 16 ] || printf '%s\n' "$co_out" | grep -q EBUSY; then
              co_ok=0
            else
              echo "ceph $co_kind ok-to-stop failed on $node: $(printf '%s\n' "$co_out" | grep . | tail -n 1 | cut -c1-300)" >&2
              exit 1
            fi
            echo "kind=$co_kind"
            echo "ok-to-stop=$co_ok"
            printf '%s\n' "$co_out" | grep . | tail -n 5 | cut -c1-300 | sed 's/^/detail=/' || true ;;
          # The active MDS hands over to a standby; refused if there is none (ceph mds ok-to-stop).
          ceph-mds-fail) printf '%s\n' "$arg" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}' || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            if ! LC_ALL=C timeout 30 ceph mds ok-to-stop "$arg" >/dev/null 2>&1; then echo "refused: no standby MDS can take over $arg" >&2; exit 3; fi
            LC_ALL=C timeout 30 ceph mds fail "$arg" >/dev/null 2>&1 || { echo "ceph mds fail $arg failed on $node" >&2; exit 1; }
            echo "failed=$arg" ;;
          # Container features written by root (pct set --features): allowlist, mount only on a privileged container.
          ct-features) case "$arg" in *:*) ;; *) refuse ;; esac
            cf_id=${arg%%:*}
            cf_line=${arg#*:}
            printf '%s\n' "$cf_id" | grep -Eqx '[1-9][0-9]{2,8}' || refuse
            cf_mount=0
            if [ "$cf_line" != _ ]; then
              case "$cf_line" in ''|,*|*,|*,,*) refuse ;; esac
              cf_n=0
              cf_seen=' '
              for cf_part in $(printf '%s' "$cf_line" | tr ',' ' '); do
                cf_n=$((cf_n + 1))
                if printf '%s\n' "$cf_part" | grep -Eqx '(nesting|keyctl|fuse|mknod|force_rw_sys)=[01]'; then
                  :
                elif printf '%s\n' "$cf_part" | grep -Eqx 'mount=(nfs|cifs)(;(nfs|cifs))?'; then
                  cf_mount=1
                else
                  refuse
                fi
                cf_key=${cf_part%%=*}
                case "$cf_seen" in *" $cf_key "*) refuse ;; esac
                cf_seen="$cf_seen$cf_key "
              done
              [ "$cf_n" -ge 1 ] && [ "$cf_n" -le 6 ] || refuse
            fi
            cf_conf="/etc/pve/lxc/$cf_id.conf"
            [ -f "$cf_conf" ] || { echo "no container $cf_id on $node" >&2; exit 3; }
            if [ "$cf_mount" = 1 ] && sed -n '/^\[/q;p' "$cf_conf" | grep -q '^unprivileged:[[:space:]]*1'; then
              echo "refused: mount needs a privileged container" >&2; exit 3
            fi
            if [ "$cf_line" = _ ]; then
              LC_ALL=C timeout 60 pct set "$cf_id" --delete features
            else
              LC_ALL=C timeout 60 pct set "$cf_id" --features "$cf_line"
            fi
            echo "features=$cf_line" ;;
          # Monitor database compacted (MON_DISK_LOW alert); size of store.db before and after.
          ceph-mon-compact) printf '%s\n' "$arg" | grep -Eqx '[A-Za-z0-9][A-Za-z0-9.-]{0,62}' || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            cm_size() { cm_s=$(LC_ALL=C timeout 60 du -sk "/var/lib/ceph/mon/ceph-$arg/store.db" 2>/dev/null | awk 'NR == 1 { print $1 }' || true); case "$cm_s" in ''|*[!0-9]*) echo '?' ;; *) echo "$cm_s" ;; esac; }
            echo "mon-store-before=$(cm_size)"
            LC_ALL=C timeout 600 ceph tell "mon.$arg" compact >/dev/null 2>&1 || { echo "ceph tell mon.$arg compact failed on $node" >&2; exit 1; }
            echo "mon-store-after=$(cm_size)"
            echo ceph-mon-compact-end ;;
        """;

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

    /// <summary>Templates placed in the script.</summary>
    private static string WithBootCeph(string script) => script
        .Replace("@BOOTCEPHCOMMANDS@", BootCephCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@KPUNIT@", KernelPurgeUnit, StringComparison.Ordinal);
}
