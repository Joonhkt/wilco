using System.Globalization;

namespace Entities.Services;

/// <summary>
///     "Clear past events" of the Ceph page: "ceph-events-clear hours:CODE[,CODE]" mutes, non-sticky, the named transient alerts
///     (<c>ceph health mute</c>, never <c>--sticky</c>). The script validates each code again against the closed allowlist of
///     <see cref="CephEventRules.ClearableCodes" /> and the duration against its bounds; everything else is refused. Pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-events-clear".</summary>
    public const int CephEventsSince = 35;

    /// <summary>Case placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string CephEventsCommands =
        """
        ceph-events-clear) ev_hours=${arg%%:*}
            ev_codes=${arg#*:}
            [ "$ev_hours" != "$arg" ] && [ -n "$ev_codes" ] && [ ${#ev_codes} -le 200 ] || refuse
            case "$ev_hours" in ''|*[!0-9]*|0*) refuse ;; esac
            [ ${#ev_hours} -le 3 ] && [ "$ev_hours" -ge @EVMIN@ ] && [ "$ev_hours" -le @EVMAX@ ] || refuse
            case "$ev_codes" in *[!A-Z_,]*|,*|*,|*,,*) refuse ;; esac
            for ev_code in $(printf '%s' "$ev_codes" | tr ',' ' '); do
                case "$ev_code" in @EVCODES@) ;; *) refuse ;; esac
            done
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            for ev_code in $(printf '%s' "$ev_codes" | tr ',' ' '); do
                ev_out=$(LC_ALL=C timeout 20 ceph health mute "$ev_code" "${ev_hours}h" 2>&1) || { echo "cannot mute $ev_code on $node: $(printf '%s' "$ev_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
                echo "muted=$ev_code hours=$ev_hours"
            done ;;
        """;

    /// <summary>Templates placed in the script (after the previous ones).</summary>
    private static string CephEventsText() => CephEventsCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@EVCODES@", string.Join('|', CephEventRules.ClearableCodes), StringComparison.Ordinal)
        .Replace("@EVMIN@", CephEventRules.MinHours.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@EVMAX@", CephEventRules.MaxHours.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
