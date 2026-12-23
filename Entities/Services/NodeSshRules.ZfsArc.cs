namespace Entities.Services;

/// <summary>
///     ZFS ARC: lines "zfs=…", "arc-…" added to "boot-facts" (read only; zfs module absent: "zfs=0" and nothing else; an unreadable
///     value gives "?", never a failure or a wait: "zpool list" runs apart, 12 s at most) and write "zfs-arc-max bytes" (everything
///     checked before writing; value set on the module and read back in arcstats, kept in /etc/modprobe.d/zfs.conf, zfs_arc_max of
///     another file commented out, initramfs rebuilt if the root is on ZFS, never during apt, dpkg or another initramfs).
///     Root not on ZFS: no initramfs (Proxmox help): the zfs module is loaded there only to mount a ZFS root, otherwise it is loaded
///     from the root and reads /etc/modprobe.d. Messages in ASCII, without accents even in the comments.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version (1.0.0-beta.2) whose "boot-facts" reads the ARC and that knows "zfs-arc-max": an older script is updated first.</summary>
    public const int ZfsArcSince = KernelPurgeSeriesSince;

    /// <summary>Systemd unit of "update-initramfs" started by "zfs-arc-max" (root on ZFS).</summary>
    public const string ZfsArcUnit = "wilco-zfs-initramfs.service";

    /// <summary>ARC lines placed at the end of "boot-facts" (before its final line).</summary>
    public const string ZfsArcFacts =
        """
        # ZFS ARC (zfs module loaded): size, maximum and minimum in force (arcstats), module values, RAM, zfs_arc_max of the files
            # in /etc/modprobe.d, root file system, size of the pools. Without the module: zfs=0. Unreadable: ? (never a failure).
            if [ -d /sys/module/zfs ]; then
              echo zfs=1
              za_num() { case "$1" in ''|*[!0-9]*) echo '?' ;; *) echo "$1" ;; esac; }
              za_stats=$(LC_ALL=C timeout 5 cat /proc/spl/kstat/zfs/arcstats 2>/dev/null || true)
              for za_k in size c_max c_min; do
                za_v=$(printf '%s\n' "$za_stats" | awk -v k="$za_k" '$1 == k { print $3; exit }' || true)
                echo "arc-$(printf '%s' "$za_k" | tr _ -)=$(za_num "$za_v")"
              done
              echo "arc-param-max=$(za_num "$(cat /sys/module/zfs/parameters/zfs_arc_max 2>/dev/null || true)")"
              echo "arc-param-min=$(za_num "$(cat /sys/module/zfs/parameters/zfs_arc_min 2>/dev/null || true)")"
              echo "mem-total-kb=$(za_num "$(awk '$1 == "MemTotal:" { print $2; exit }' /proc/meminfo 2>/dev/null || true)")"
              set +f
              for za_f in /etc/modprobe.d/*.conf; do
                set -f
                [ -f "$za_f" ] || continue
                for za_v in $(sed -n 's/^[[:space:]]*options[[:space:]][[:space:]]*zfs[[:space:]].*zfs[-_]arc[-_]max=\([^[:space:]]*\).*/\1/p' "$za_f" 2>/dev/null || true); do
                  echo "arc-conf=$(za_num "$za_v") $za_f"
                done
              done
              set -f
              za_fs=$(LC_ALL=C timeout 10 findmnt -n -o FSTYPE / 2>/dev/null || true)
              [ -n "$za_fs" ] || za_fs=$(awk '$2 == "/" { t = $3 } END { print t }' /proc/mounts 2>/dev/null || true)
              case "$za_fs" in ''|*[!a-z0-9._-]*) za_fs='?' ;; esac
              echo "root-fs=$za_fs"
              if command -v zpool >/dev/null 2>&1; then
                # zpool list in a detached subshell, waited for 12 s at most: a stuck pool (zpool frozen in the kernel, which timeout cannot
                # kill) never holds boot-facts back. Unreadable or too long: zpool-size=? (no alert without the size of the pools).
                za_dir=$(mktemp -d 2>/dev/null || true)
                if [ -n "$za_dir" ] && [ -d "$za_dir" ]; then
                  ( if LC_ALL=C timeout -k 2 10 zpool list -Hp -o size > "$za_dir/part" 2>/dev/null; then mv -f "$za_dir/part" "$za_dir/done"; else : > "$za_dir/failed"; fi ) </dev/null >/dev/null 2>&1 &
                  za_n=0
                  while [ ! -e "$za_dir/done" ] && [ ! -e "$za_dir/failed" ] && [ "$za_n" -lt 120 ]; do sleep 0.1; za_n=$((za_n + 1)); done
                  if [ -e "$za_dir/done" ]; then
                    awk '{ if ($1 ~ /^[0-9]+$/) print "zpool-size=" $1; else print "zpool-size=?" }' "$za_dir/done" 2>/dev/null || echo 'zpool-size=?'
                  else
                    echo 'zpool-size=?'
                  fi
                  rm -f "$za_dir/part" "$za_dir/done" "$za_dir/failed" 2>/dev/null || true
                  rmdir "$za_dir" 2>/dev/null || true
                else
                  echo 'zpool-size=?'
                fi
              fi
            else
              echo zfs=0
            fi
        """;

    /// <summary>"zfs-arc-max" case placed in the script's "case".</summary>
    public const string ZfsArcCommands =
        """
        # Maximum of the ZFS ARC (bytes, 9 to 14 digits). Everything is checked before the first write: module, RAM, c_min, one at a time
          # (lock), readable root; root on ZFS: no package or initramfs work in progress (two update-initramfs at once damage the initrd);
          # zfs_arc_max on a line continued by "\": refused, to be fixed by hand. Then: set on the module and read back in arcstats (c_max:
          # ZFS keeps in the parameter a value that it ignores), saved in /etc/modprobe.d/zfs.conf first (option replaced, other lines
          # kept), zfs_arc_max of another file then commented out as "# wilco-arc:" (its other options kept). .wilco-bak copy of
          # each file touched, the first one kept (a link stays a link; empty: no file before); written through a temporary
          # file (file permissions kept, sync) then mv; a single value read back in the folder before rebuilding the initramfs
          # (root on ZFS, systemd unit followed). Value ignored by ZFS or zfs.conf not written: previous value put back, nothing is kept.
          zfs-arc-max) printf '%s\n' "$arg" | grep -Eqx '[1-9][0-9]{8,13}' || refuse
            [ -d /sys/module/zfs ] || { echo "no zfs module on $node" >&2; exit 3; }
            zm_mem=$(awk '$1 == "MemTotal:" { print $2; exit }' /proc/meminfo 2>/dev/null || true)
            case "$zm_mem" in ''|*[!0-9]*) echo "memory unreadable on $node" >&2; exit 3 ;; esac
            [ "$arg" -lt $((zm_mem * 1024)) ] || { echo "refused: $arg bytes is not below the memory of $node" >&2; exit 3; }
            zm_stats=/proc/spl/kstat/zfs/arcstats
            zm_min=$(awk '$1 == "c_min" { print $3; exit }' "$zm_stats" 2>/dev/null || true)
            case "$zm_min" in ''|*[!0-9]*) echo "arc c_min unreadable on $node" >&2; exit 3 ;; esac
            [ "$arg" -gt "$zm_min" ] || { echo "refused: zfs_arc_max must be above the arc minimum ($zm_min bytes) on $node" >&2; exit 3; }
            zm_param=/sys/module/zfs/parameters/zfs_arc_max
            zm_dir=/etc/modprobe.d
            zm_conf=$zm_dir/zfs.conf
            zm_unit=@ZAUNIT@
            mkdir -p /run/lock
            exec 8>/run/lock/wilco-zfs-arc
            flock -n 8 || { echo "refused: zfs_arc_max is already being set on $node" >&2; exit 3; }
            zm_fs=$(LC_ALL=C timeout 10 findmnt -n -o FSTYPE / 2>/dev/null || true)
            [ -n "$zm_fs" ] || zm_fs=$(awk '$2 == "/" { t = $3 } END { print t }' /proc/mounts 2>/dev/null || true)
            case "$zm_fs" in ''|*[!a-z0-9._-]*) echo "refused: root filesystem unreadable on $node" >&2; exit 3 ;; esac
            if [ "$zm_fs" = zfs ]; then
              command -v update-initramfs >/dev/null 2>&1 || { echo "refused: no update-initramfs on $node (root on ZFS)" >&2; exit 3; }
              if systemctl is-active --quiet "$zm_unit"; then echo "refused: the initramfs of $node is still being rebuilt, retry later" >&2; exit 3; fi
              if pgrep -x 'apt|apt-get|dpkg|unattended-upgr|update-initramf|mkinitramfs|proxmox-boot-to' >/dev/null 2>&1; then
                echo "refused: packages or initramfs busy on $node (apt, dpkg, update-initramfs or proxmox-boot-tool running), retry later" >&2; exit 3
              fi
            fi
            mkdir -p "$zm_dir"
            set +f
            for zm_f in "$zm_dir"/*.conf; do
              set -f
              [ -f "$zm_f" ] || continue
              zm_cont=$(awk '{ line = buf $0
                  if (line ~ /\\\r?$/) { sub(/\\\r?$/, " ", line); buf = line; joined = 1; next }
                  if (joined && line ~ /^[ \t]*options[ \t]+zfs[ \t]/ && line ~ /zfs[-_]arc[-_]max=/) bad = 1
                  buf = ""; joined = 0 }
                END { print bad + 0 }' "$zm_f" 2>/dev/null || true)
              [ "$zm_cont" = 0 ] || { echo "refused: zfs_arc_max sits on a continued line (or the file is unreadable) in $zm_f on $node: edit it by hand" >&2; exit 3; }
            done
            set -f
            zm_old=$(cat "$zm_param" 2>/dev/null || true)
            zm_back() { case "$zm_old" in ''|*[!0-9]*) ;; *) printf '%s\n' "$zm_old" > "$zm_param" 2>/dev/null || true ;; esac; }
            printf '%s\n' "$arg" > "$zm_param" || { echo "cannot write $zm_param on $node: nothing changed" >&2; exit 1; }
            zm_now=$(awk '$1 == "c_max" { print $3; exit }' "$zm_stats" 2>/dev/null || true)
            if [ "$zm_now" != "$arg" ]; then
              zm_back
              echo "zfs ignored zfs_arc_max=$arg on $node (arc maximum still ${zm_now:-?} bytes): nothing changed" >&2; exit 1
            fi
            # own=1: zfs.conf, the first zfs_arc_max option takes the value (added at the end otherwise), the next ones go away.
            # own=0: other file, line commented out, its other options rewritten on a separate line.
            zm_awk='/^[ \t]*options[ \t]+zfs[ \t]/ && /zfs[-_]arc[-_]max=/ {
                rest = ""
                for (i = 3; i <= NF; i++) {
                  if ($i ~ /^zfs[-_]arc[-_]max=/) { if (own == 1 && !done) { rest = rest " zfs_arc_max=" v; done = 1 } }
                  else rest = rest " " $i
                }
                if (own != 1) print "# wilco-arc: " $0
                if (rest != "") print "options zfs" rest
                next
              }
              { print }
              END { if (own == 1 && !done) print "options zfs zfs_arc_max=" v }'
            zm_write() {
              if [ ! -e "$1.wilco-bak" ] && [ ! -L "$1.wilco-bak" ]; then
                if [ -e "$1" ] || [ -L "$1" ]; then cp -a "$1" "$1.wilco-bak" || return 1; else : > "$1.wilco-bak" || return 1; fi
              fi
              zm_src=/dev/null
              if [ -f "$1" ]; then zm_src=$1; cp -p "$1" "$1.wilco-new" || return 1; fi
              awk -v own="$2" -v v="$arg" "$zm_awk" "$zm_src" > "$1.wilco-new" || return 1
              [ -s "$1.wilco-new" ] || return 1
              [ -f "$1" ] || chmod 644 "$1.wilco-new" || return 1
              sync "$1.wilco-new" 2>/dev/null || true
              mv -f "$1.wilco-new" "$1"
            }
            zm_write "$zm_conf" 1 || { zm_back; echo "cannot write $zm_conf on $node: nothing kept, previous zfs_arc_max put back on the module" >&2; exit 1; }
            set +f
            for zm_f in "$zm_dir"/*.conf; do
              set -f
              [ -f "$zm_f" ] && [ "$zm_f" != "$zm_conf" ] || continue
              grep -Eq '^[[:space:]]*options[[:space:]]+zfs[[:space:]].*zfs[-_]arc[-_]max=' "$zm_f" 2>/dev/null || continue
              zm_write "$zm_f" 0 || { echo "cannot write $zm_f on $node: zfs_arc_max applied and written to $zm_conf, but $zm_f still sets its own value (initramfs not rebuilt)" >&2; exit 1; }
              echo "commented=$zm_f"
            done
            set -f
            sync "$zm_dir" 2>/dev/null || true
            zm_seen=
            set +f
            for zm_f in "$zm_dir"/*.conf; do
              set -f
              [ -f "$zm_f" ] || continue
              for zm_v in $(sed -n 's/^[[:space:]]*options[[:space:]][[:space:]]*zfs[[:space:]].*zfs[-_]arc[-_]max=\([^[:space:]]*\).*/\1/p' "$zm_f" 2>/dev/null || true); do
                zm_seen="$zm_seen $zm_f=$zm_v"
              done
            done
            set -f
            [ "$zm_seen" = " $zm_conf=$arg" ] || { echo "unexpected zfs_arc_max left in $zm_dir on $node:$zm_seen (applied on the module; check these files before a reboot; initramfs not rebuilt)" >&2; exit 1; }
            if [ "$zm_fs" = zfs ]; then
              systemctl reset-failed "$zm_unit" >/dev/null 2>&1 || true
              journalctl -f -n 0 -o cat -u "$zm_unit" 8>&- &
              zm_follow=$!
              zm_status=0
              systemd-run --unit="$zm_unit" --wait --quiet update-initramfs -u -k all || zm_status=$?
              sleep 1
              kill "$zm_follow" 2>/dev/null || true
              [ "$zm_status" -eq 0 ] || { echo "update-initramfs failed (code $zm_status) on $node: zfs_arc_max applied and written to $zm_conf, initramfs not updated (journalctl -u $zm_unit)" >&2; exit 1; }
              zm_init=updated
            else
              zm_init=skipped
            fi
            echo "arc-max=$zm_now"
            echo "persisted=$zm_conf"
            echo "initramfs=$zm_init"
            echo "arc-size=$(awk '$1 == "size" { print $3; exit }' "$zm_stats" 2>/dev/null || true)" ;;
        """;

    /// <summary>Templates placed in the script (after "boot-facts", where the ARC lines take the place of @ZFSARCFACTS@).</summary>
    private static string WithZfsArc(string script) => script
        .Replace("@ZFSARCFACTS@", ZfsArcFacts.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@ZFSARCCOMMANDS@", ZfsArcCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("@ZAUNIT@", ZfsArcUnit, StringComparison.Ordinal);
}
