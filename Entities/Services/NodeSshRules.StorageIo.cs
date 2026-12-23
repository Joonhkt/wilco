namespace Entities.Services;

/// <summary>
///     Live, storage other than Ceph: "disk-io &lt;seconds&gt;" reads on the node what Proxmox does not give for ZFS or LVM: the
///     operations, throughput and wait of ZFS pools (zpool iostat -l) and disks (iostat -x, sysstat package). Read only, no
///     installation: a missing tool is stated in the response ("zpool-absent", "iostat-absent"; "iostat-failed: reason" if the
///     installation of sysstat by the script, see <see cref="Dependencies" />, failed). Both measurements run at the same time, over
///     the requested seconds (1 to 10, bound of the script). Everything sent to the node is pure ASCII.
///     The output is read with <see cref="StorageIoParser" />.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "disk-io" (28, still to be installed: its number has not changed).</summary>
    public const int StorageIoSince = 28;

    /// <summary>"disk-io": maximum seconds of measurement (bound of the script).</summary>
    public const int StorageIoMaxSeconds = 10;

    /// <summary>SSH measurement of a node's storage: never shorter (one SSH connection per measurement), even with live at 1 s.</summary>
    public const int StorageIoMinSeconds = 5;

    /// <summary>
    ///     Case placed in the script's "case". "-y" discards the reading since boot: a single reading, over the requested seconds. "-N"
    ///     gives LVM volumes their name (pve-data) rather than dm-N. Bounded delay, tool errors discarded.
    ///     Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string StorageIoCommands =
        """
        disk-io) case "$arg" in [1-9]|10) ;; *) refuse ;; esac
            io_tmp=$(mktemp)
            trap 'rm -f "$io_tmp"' EXIT
            if command -v zpool >/dev/null 2>&1; then
              LC_ALL=C timeout 30 zpool iostat -Hpy -l "$arg" 1 > "$io_tmp" 2>/dev/null &
              io_pid=$!
            else
              io_pid=
            fi
            if command -v iostat >/dev/null 2>&1; then
              echo "iostat-begin"
              LC_ALL=C S_COLORS=never timeout 30 iostat -dxyN "$arg" 1 2>/dev/null || true
              echo "iostat-end"
            else
              echo "iostat-absent"
              # The script could not set sysstat up: its reason (one line, 200 characters at most).
              if [ -s "$conf/deps-failed" ]; then echo "iostat-failed: $(head -n 1 "$conf/deps-failed" | cut -c1-200)"; fi
            fi
            if [ -n "$io_pid" ]; then
              wait "$io_pid" || true
              echo "zpool-begin"
              cat "$io_tmp"
              echo "zpool-end"
            else
              echo "zpool-absent"
            fi ;;
        """;

    /// <summary>Template of "disk-io" placed in the script.</summary>
    private static string WithStorageIo(string script) => script
        .Replace("@IOCOMMANDS@", StorageIoCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
}
