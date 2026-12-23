namespace Entities.Services;

/// <summary>
///     CRUSH rules tab of the Ceph page: "crush-rule-new" (simple replicated rule), "crush-rule-rm" (rule removed, Ceph refuses a
///     rule in use), "crush-rule-rename". Arguments checked by <see cref="CephCrushRuleRules" />, then by the script with the same
///     forms. Messages in ASCII, without accents even in the comments.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows the three CRUSH rule commands: any application version (an old integer does not know them).</summary>
    public const int CrushRulesSince = NodeScriptVersion.AppBase;

    /// <summary>Cases placed in the script's "case".</summary>
    public const string CrushRuleCommands =
        """
        # CRUSH rules of the Ceph page. Names: a letter or a digit, then letters, digits, . _ - (64 at most).
          crush-rule-new) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[a-z][a-z0-9_]{0,31}:(_|[a-z0-9][a-z0-9_]{0,15})$' || refuse
            cr_name=${arg%%:*}; cr_rest=${arg#*:}; cr_root=${cr_rest%%:*}; cr_rest=${cr_rest#*:}; cr_type=${cr_rest%%:*}; cr_class=${cr_rest#*:}
            [ "$cr_class" != _ ] || cr_class=
            case "$cr_name" in wilco_sites_*|wilco_hosts_*) echo "reserved rule name" >&2; exit 3 ;; esac
            if ceph osd crush rule ls | grep -qxF -- "$cr_name"; then echo "rule $cr_name exists" >&2; exit 3; fi
            ceph osd crush rule create-replicated "$cr_name" "$cr_root" "$cr_type" ${cr_class:+"$cr_class"}
            echo "rule=$cr_name" ;;
          crush-rule-rm) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse
            [ "$arg" != replicated_rule ] || { echo "default rule kept" >&2; exit 3; }
            ceph osd crush rule rm "$arg"
            echo "removed=$arg" ;;
          crush-rule-rename) printf '%s' "$arg" | grep -Eq '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}:[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' || refuse
            cr_from=${arg%%:*}; cr_to=${arg#*:}
            # Only use: the temporary rule of a change takes its name back (x-new to x; long name: first 60 characters).
            case "$cr_from" in *-new) ;; *) refuse ;; esac
            case "$cr_to" in "${cr_from%-new}"*) ;; *) refuse ;; esac
            case "$cr_to" in replicated_rule|wilco_sites_*|wilco_hosts_*) refuse ;; esac
            if ceph osd crush rule ls | grep -qxF -- "$cr_to"; then echo "rule $cr_to exists" >&2; exit 3; fi
            ceph osd crush rule rename "$cr_from" "$cr_to"
            echo "renamed=$cr_to" ;;
        """;

    /// <summary>Template placed in the script.</summary>
    private static string WithCrushRules(string script) =>
        script.Replace("@CRUSHRULECOMMANDS@", CrushRuleCommands.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
}
