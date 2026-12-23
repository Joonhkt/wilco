using System.Globalization;

namespace Entities.Services;

/// <summary>
///     "Clean up the alerts" and BlueStore's past slow operations: "ceph-config-get &lt;key&gt;" reads, without changing anything,
///     the lifetime of the alert (<c>bluestore_slow_ops_warn_lifetime</c>, the only accepted key); "ceph-mute CODE:seconds" mutes
///     the alert for that duration (<c>ceph health mute</c>, never <c>--sticky</c>: Ceph shows it again by itself if it gets
///     worse). Strict allowlist of codes (<see cref="CephPastAlertRules.SlowOpAlert" /> only), bounded duration; everything else is
///     refused. A single argument (the script accepts only one): the code and the duration are separated by ":". Everything sent to
///     the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-config-get" and "ceph-mute".</summary>
    public const int CephMuteSince = 32;

    /// <summary>
    ///     Case placed in the script's "case". Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string CephMuteCommands =
        """
        ceph-config-get) case "$arg" in @MUTEKEY@) ;; *) refuse ;; esac
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            cfg_out=$(LC_ALL=C timeout 20 ceph config get osd "$arg" 2>&1) || { echo "ceph config get failed on $node: $(printf '%s' "$cfg_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            cfg_out=${cfg_out%%.*}
            printf '%s' "$cfg_out" | grep -Eq '^[0-9]{1,10}$' || { echo "unexpected value for $arg on $node" >&2; exit 1; }
            echo "value=$cfg_out" ;;
        ceph-mute) mute_code=${arg%%:*}
            mute_secs=${arg#*:}
            [ "$mute_code" != "$arg" ] || refuse
            case "$mute_code" in @MUTECODES@) ;; *) refuse ;; esac
            case "$mute_secs" in ''|*[!0-9]*|0?*) refuse ;; esac
            [ ${#mute_secs} -le 7 ] && [ "$mute_secs" -ge @MUTEMIN@ ] && [ "$mute_secs" -le @MUTEMAX@ ] || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            mute_out=$(LC_ALL=C timeout 20 ceph health mute "$mute_code" "${mute_secs}s" 2>&1) || { echo "cannot mute $mute_code on $node: $(printf '%s' "$mute_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            echo "muted=$mute_code seconds=$mute_secs" ;;
        """;

    /// <summary>Templates placed in the script (after the previous ones).</summary>
    private static string CephMuteText() => CephMuteCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@MUTEKEY@", CephPastAlertRules.SlowOpLifetimeKey, StringComparison.Ordinal)
        .Replace("@MUTECODES@", CephPastAlertRules.SlowOpAlert, StringComparison.Ordinal)
        .Replace("@MUTEMIN@", CephPastAlertRules.MinMuteSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@MUTEMAX@", CephPastAlertRules.MaxMuteSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
