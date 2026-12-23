namespace Entities.Services;

/// <summary>
///     "disk-sed-scan" reads, for each disk of the node, whether it can encrypt by itself (SED, TCG Opal or Enterprise) and whether
///     locking is enabled. Read only: nvme id-ctrl (OACS), nvme security-recv protocol 1 ComID 1 (level 0 discovery, read only by
///     the standard), smartctl -i and --identify (SATA), sedutil-cli --query if it is already there. Never any installation, never a
///     security-send or other command that changes the state of a disk. Output read by <see cref="DiskSedRules.Parse" />.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "disk-sed-scan".</summary>
    public const int SedScanSince = 69;

    /// <summary>
    ///     Case placed in the script's "case". Whole disks only (sd, nvme, hd, vd), one block per disk opened by "disk=/dev/x tran=y".
    ///     Each tool has its timeout, its errors are discarded: an unreadable disk gives an empty block, never a failure.
    ///     Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string SedScanCommands =
        """
        # Hardware encryption (SED) of each disk, read-only. nvme security-recv protocol 1 ComID 1 =
          # TCG level 0 discovery (read-only). Nothing is put on the node; never a security-send or a command that changes the state of a disk.
          disk-sed-scan) no_arg
            for sd_dev in $(lsblk -dn -o NAME,TYPE 2>/dev/null | awk '$2 == "disk" { print $1 }'); do
              case "$sd_dev" in sd*|nvme*|hd*|vd*) ;; *) continue ;; esac
              sd_path="/dev/$sd_dev"
              sd_tran=$(lsblk -dn -o TRAN "$sd_path" 2>/dev/null | tr -cd 'a-z0-9')
              echo "disk=$sd_path tran=$sd_tran"
              if command -v sedutil-cli >/dev/null 2>&1; then
                echo "sedutil-begin"
                LC_ALL=C timeout 15 sedutil-cli --query "$sd_path" 2>&1 | head -n 80 || true
                echo "sedutil-end"
              fi
              case "$sd_dev" in
                nvme*)
                  if command -v nvme >/dev/null 2>&1; then
                    echo "oacs=$(LC_ALL=C timeout 10 nvme id-ctrl "$sd_path" 2>/dev/null | awk -F: '$1 ~ /^oacs/ { gsub(/ /, "", $2); print $2; exit }')"
                    echo "l0=$(LC_ALL=C timeout 10 nvme security-recv "$sd_path" --secp=1 --spsp=1 --size=2048 --al=2048 --raw-binary 2>/dev/null | od -An -v -tx1 | tr -cd '0-9a-f' | cut -c1-4096)"
                  else
                    echo "nvme-absent"
                  fi ;;
              esac
              if command -v smartctl >/dev/null 2>&1; then
                echo "smart-begin"
                LC_ALL=C timeout 15 smartctl -i "$sd_path" 2>/dev/null | grep -E '^(ATA Security is|Optional Admin Commands|Transport protocol)' | head -n 5 || true
                echo "smart-end"
                case "$sd_dev" in
                  sd*|hd*)
                    echo "identify-begin"
                    LC_ALL=C timeout 15 smartctl --identify "$sd_path" 2>/dev/null | grep -i 'Trusted Computing' | head -n 5 || true
                    echo "identify-end" ;;
                esac
              fi
            done
            echo "sed-scan-end" ;;
        """;

    /// <summary>Template of "disk-sed-scan" placed in the script.</summary>
    private static string WithSed(string script) => script
        .Replace("@SEDCOMMANDS@", SedScanCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
}
