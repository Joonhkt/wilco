using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Second corosync link: "corosync-ping &lt;ip&gt;" tests an address from this node (read only); "corosync-conf-read" returns
///     /etc/pve/corosync.conf (read only); "corosync-link-write" replaces corosync.conf with the text received on standard input.
///     Invariants checked again on the node before writing: cluster in quorum, config_version exactly +1, no line removed (apart
///     from the old config_version), lines of link 0 and of the nodes identical, only addresses of links 1 to 7,
///     "interface { linknumber }" blocks and the version added. The old file is kept in /root ("saved="), the new one installed as
///     Proxmox says (corosync.conf.new then mv), reloaded, then awaited: version loaded and quorum. Otherwise rollback: the saved
///     file is put back with config_version +2 ("rolledback=", exit 4); if quorum is lost, the restore command is given (exit 5).
///     Everything sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "corosync-ping", "corosync-conf-read" and "corosync-link-write".</summary>
    public const int CorosyncSince = 47;

    /// <summary>"corosync-links" returns the state of this node's corosync links (read only).</summary>
    public const int CorosyncLinksSince = 51;

    /// <summary>"chrony-tracking" returns <c>chronyc tracking</c> (read only, clock offset in milliseconds).</summary>
    public const int ChronySince = 54;

    /// <summary>"nic-speeds" returns the negotiated speed of each physical card (read only).</summary>
    public const int NicSpeedsSince = 55;

    /// <summary>
    ///     "corosync-link-edit" replaces corosync.conf with the text received (address of a link 1 to 7 changed, link 1 to 7 removed,
    ///     knet priority). Checked again on the node before writing: quorum, config_version exactly +1, lines of link 0 and of the nodes
    ///     identical (linknumber 0 included), balanced braces, only address lines of links 1 to 7, interface block lines and priority
    ///     lines added or removed. Applied then awaited: version loaded, quorum AND as many votes as before; otherwise rollback
    ///     (config_version +2, exit 4), quorum lost: restore command (exit 5).
    /// </summary>
    public const int CorosyncEditSince = 65;

    /// <summary>Maximum size of corosync.conf read or written (bytes).</summary>
    public const int CorosyncConfMaxBytes = 65536;

    /// <summary>Maximum wait for the reload (seconds) before rollback.</summary>
    public const int CorosyncApplySeconds = 60;

    /// <summary>Cases placed in the script's "case". Messages in ASCII, without accents even in the comments.</summary>
    public const string CorosyncCommands =
        """
        corosync-ping) printf '%s' "$arg" | grep -Eq '^([0-9]{1,3}[.]){3}[0-9]{1,3}$|^[0-9A-Fa-f:]{2,39}$' || refuse
            if LC_ALL=C ping -c 2 -i 0.3 -W 2 -q "$arg" >/dev/null 2>&1; then echo reach=1; else echo reach=0; fi ;;
        corosync-links) no_arg
            command -v corosync-cfgtool >/dev/null 2>&1 || { echo "corosync missing on $node" >&2; exit 3; }
            LC_ALL=C corosync-cfgtool -s ;;
        chrony-tracking) no_arg
            command -v chronyc >/dev/null 2>&1 || { echo "chrony missing on $node" >&2; exit 3; }
            LC_ALL=C chronyc tracking ;;
        nic-speeds) no_arg
            set +f
            for nic_p in /sys/class/net/*; do
                [ -e "$nic_p/device" ] || continue
                nic_n=${nic_p##*/}
                nic_s=""
                if command -v ethtool >/dev/null 2>&1; then nic_s=$(LC_ALL=C ethtool "$nic_n" 2>/dev/null | sed -n 's/^[[:space:]]*Speed:[[:space:]]*\([0-9]\{1,7\}\)Mb.*$/\1/p' | head -n 1); fi
                [ -n "$nic_s" ] || nic_s=$(cat "$nic_p/speed" 2>/dev/null || true)
                case "$nic_s" in ''|*[!0-9]*) nic_s=0 ;; esac
                echo "nic=$nic_n speed=$nic_s"
            done
            set -f ;;
        corosync-conf-read) no_arg
            [ -f /etc/pve/corosync.conf ] || { echo "no corosync.conf on $node" >&2; exit 3; }
            [ "$(wc -c < /etc/pve/corosync.conf)" -le @COROMAX@ ] || { echo "corosync.conf too large on $node" >&2; exit 3; }
            cat /etc/pve/corosync.conf ;;
        corosync-link-write) no_arg
            cs_conf=/etc/pve/corosync.conf
            [ -f "$cs_conf" ] || { echo "no corosync.conf on $node" >&2; exit 3; }
            cs_quorate() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | grep -Eq '^Quorate:[[:space:]]+Yes'; }
            cs_ver() { sed -n 's/^[[:space:]]*config_version:[[:space:]]*\([0-9]\{1,9\}\)[[:space:]]*$/\1/p' "$1" 2>/dev/null | head -n 1; }
            cs_put() { cp -- "$1" /etc/pve/corosync.conf.new && mv -f -- /etc/pve/corosync.conf.new "$cs_conf"; }
            cs_reload() { cs_w=0; while [ "$cs_w" -lt @COROWAIT@ ]; do sleep 2; cs_w=$((cs_w + 2)); [ "$(cs_ver /etc/corosync/corosync.conf)" = "$1" ] && break; done; corosync-cfgtool -R >/dev/null 2>&1 || true; }
            cs_quorate || { echo "cluster not quorate on $node: nothing written" >&2; exit 3; }
            cs_new=$(mktemp) || exit 1
            head -c @COROMAX1@ > "$cs_new"
            cs_old_ver=$(cs_ver "$cs_conf")
            cs_new_ver=$(cs_ver "$cs_new")
            cs_keep='^[[:space:]]*(name|nodeid|quorum_votes|ring0_addr|link0_addr|cluster_name|secauth|version|ip_version|link_mode|provider):'
            cs_add='^>[[:space:]]*((ring|link)[1-7]_addr:[[:space:]]*[0-9A-Fa-f.:]{2,45}|interface[[:space:]]*[{]|linknumber:[[:space:]]*[1-7]|[}]|config_version:[[:space:]]*[0-9]{1,9})[[:space:]]*$'
            cs_bad=""
            { [ -s "$cs_new" ] && [ "$(wc -c < "$cs_new")" -le @COROMAX@ ]; } || cs_bad="size"
            { [ -n "$cs_old_ver" ] && [ -n "$cs_new_ver" ] && [ "$cs_new_ver" -eq $((cs_old_ver + 1)) ]; } || cs_bad="$cs_bad version"
            [ "$(grep -E "$cs_keep" "$cs_conf" || true)" = "$(grep -E "$cs_keep" "$cs_new" || true)" ] || cs_bad="$cs_bad link0"
            cs_diff=$(LC_ALL=C diff -- "$cs_conf" "$cs_new" || true)
            cs_rm=$(printf '%s\n' "$cs_diff" | grep '^<' | grep -Evc '^<[[:space:]]*config_version:' || true)
            cs_in=$(printf '%s\n' "$cs_diff" | grep '^>' | grep -Evc "$cs_add" || true)
            cs_links=$(printf '%s\n' "$cs_diff" | grep -Ec '^>[[:space:]]*(ring|link)[1-7]_addr:' || true)
            [ "$cs_rm" = 0 ] || cs_bad="$cs_bad removed"
            [ "$cs_in" = 0 ] || cs_bad="$cs_bad added"
            [ "$cs_links" != 0 ] || cs_bad="$cs_bad nolink"
            if [ -n "$cs_bad" ]; then rm -f -- "$cs_new"; echo "refused:$cs_bad" >&2; exit 3; fi
            cs_save="/root/wilco-corosync.conf.$(date +%s)"
            cp -p -- "$cs_conf" "$cs_save" || { rm -f -- "$cs_new"; echo "cannot save corosync.conf" >&2; exit 1; }
            echo "saved=$cs_save"
            cs_put "$cs_new" || { rm -f -- "$cs_new" /etc/pve/corosync.conf.new; echo "cannot write corosync.conf: nothing changed" >&2; exit 1; }
            rm -f -- "$cs_new"
            echo "written=$cs_new_ver"
            cs_reload "$cs_new_ver"
            cs_t=0
            while [ "$cs_t" -lt @COROWAIT@ ]; do
              cs_run=$(LC_ALL=C corosync-cmapctl -g totem.config_version 2>/dev/null | sed -n 's/^.*= *//p')
              if [ "$cs_run" = "$cs_new_ver" ] && cs_quorate; then echo "applied=$cs_new_ver"; exit 0; fi
              sleep 2; cs_t=$((cs_t + 2))
            done
            echo "not applied within @COROWAIT@ s" >&2
            if cs_quorate; then
              cs_back_ver=$((cs_new_ver + 1))
              cs_back=$(mktemp) || exit 1
              sed "s/^\([[:space:]]*config_version:[[:space:]]*\)[0-9]\{1,9\}[[:space:]]*$/\1$cs_back_ver/" "$cs_save" > "$cs_back"
              if cs_put "$cs_back"; then rm -f -- "$cs_back"; cs_reload "$cs_back_ver"; echo "rolledback=$cs_back_ver"; echo "rolled back to $cs_save (config_version $cs_back_ver)" >&2; exit 4; fi
              rm -f -- "$cs_back" /etc/pve/corosync.conf.new
            fi
            echo "quorum lost: restore $cs_save by hand, config_version above $cs_new_ver" >&2
            exit 5 ;;
        corosync-link-edit) no_arg
            ce_conf=/etc/pve/corosync.conf
            [ -f "$ce_conf" ] || { echo "no corosync.conf on $node" >&2; exit 3; }
            ce_quorate() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | grep -Eq '^Quorate:[[:space:]]+Yes'; }
            ce_votes() { LC_ALL=C corosync-quorumtool -s 2>/dev/null | sed -n 's/^Total votes:[[:space:]]*\([0-9]\{1,4\}\)[[:space:]]*$/\1/p' | head -n 1; }
            ce_ver() { sed -n 's/^[[:space:]]*config_version:[[:space:]]*\([0-9]\{1,9\}\)[[:space:]]*$/\1/p' "$1" 2>/dev/null | head -n 1; }
            ce_put() { cp -- "$1" /etc/pve/corosync.conf.new && mv -f -- /etc/pve/corosync.conf.new "$ce_conf"; }
            ce_reload() { ce_w=0; while [ "$ce_w" -lt @COROWAIT@ ]; do sleep 2; ce_w=$((ce_w + 2)); [ "$(ce_ver /etc/corosync/corosync.conf)" = "$1" ] && break; done; corosync-cfgtool -R >/dev/null 2>&1 || true; }
            ce_quorate || { echo "cluster not quorate on $node: nothing written" >&2; exit 3; }
            ce_before=$(ce_votes)
            [ -n "$ce_before" ] || { echo "cannot read votes on $node: nothing written" >&2; exit 3; }
            echo "votes-before=$ce_before"
            ce_new=$(mktemp) || exit 1
            head -c @COROMAX1@ > "$ce_new"
            ce_old_ver=$(ce_ver "$ce_conf")
            ce_new_ver=$(ce_ver "$ce_new")
            ce_keep='^[[:space:]]*(name|nodeid|quorum_votes|ring0_addr|link0_addr|cluster_name|secauth|version|ip_version|link_mode|provider|transport):'
            ce_ok='^[<>][[:space:]]*((ring|link)[1-7]_addr:[[:space:]]*[0-9A-Fa-f.:]{2,45}|interface[[:space:]]*[{]|linknumber:[[:space:]]*[1-7]|knet_link_priority:[[:space:]]*[0-9]{1,3}|[}]|config_version:[[:space:]]*[0-9]{1,9})[[:space:]]*$'
            ce_bad=""
            { [ -s "$ce_new" ] && [ "$(wc -c < "$ce_new")" -le @COROMAX@ ]; } || ce_bad="size"
            { [ -n "$ce_old_ver" ] && [ -n "$ce_new_ver" ] && [ "$ce_new_ver" -eq $((ce_old_ver + 1)) ]; } || ce_bad="$ce_bad version"
            [ "$(grep -E "$ce_keep" "$ce_conf" || true)" = "$(grep -E "$ce_keep" "$ce_new" || true)" ] || ce_bad="$ce_bad link0"
            [ "$(grep -Ec '^[[:space:]]*linknumber:[[:space:]]*0[[:space:]]*$' "$ce_conf" || true)" = "$(grep -Ec '^[[:space:]]*linknumber:[[:space:]]*0[[:space:]]*$' "$ce_new" || true)" ] || ce_bad="$ce_bad link0"
            [ "$(grep -Ec '[{][[:space:]]*$' "$ce_new" || true)" = "$(grep -Ec '^[[:space:]]*[}][[:space:]]*$' "$ce_new" || true)" ] || ce_bad="$ce_bad braces"
            ce_diff=$(LC_ALL=C diff -- "$ce_conf" "$ce_new" | grep '^[<>]' || true)
            ce_other=$(printf '%s\n' "$ce_diff" | grep -v '^$' | grep -Evc "$ce_ok" || true)
            ce_links=$(printf '%s\n' "$ce_diff" | grep -Ec '^[<>][[:space:]]*((ring|link)[1-7]_addr|knet_link_priority):' || true)
            [ "$ce_other" = 0 ] || ce_bad="$ce_bad changed"
            [ "$ce_links" != 0 ] || ce_bad="$ce_bad nolink"
            if [ -n "$ce_bad" ]; then rm -f -- "$ce_new"; echo "refused:$ce_bad" >&2; exit 3; fi
            ce_save="/root/wilco-corosync.conf.$(date +%s)"
            cp -p -- "$ce_conf" "$ce_save" || { rm -f -- "$ce_new"; echo "cannot save corosync.conf" >&2; exit 1; }
            echo "saved=$ce_save"
            ce_put "$ce_new" || { rm -f -- "$ce_new" /etc/pve/corosync.conf.new; echo "cannot write corosync.conf: nothing changed" >&2; exit 1; }
            rm -f -- "$ce_new"
            echo "written=$ce_new_ver"
            ce_reload "$ce_new_ver"
            ce_t=0
            while [ "$ce_t" -lt @COROWAIT@ ]; do
              ce_run=$(LC_ALL=C corosync-cmapctl -g totem.config_version 2>/dev/null | sed -n 's/^.*= *//p')
              ce_now=$(ce_votes)
              if [ "$ce_run" = "$ce_new_ver" ] && ce_quorate && [ -n "$ce_now" ] && [ "$ce_now" -ge "$ce_before" ]; then echo "votes-after=$ce_now"; echo "applied=$ce_new_ver"; exit 0; fi
              sleep 2; ce_t=$((ce_t + 2))
            done
            echo "votes-after=$(ce_votes)"
            echo "not applied or votes lost within @COROWAIT@ s" >&2
            if ce_quorate; then
              ce_back_ver=$((ce_new_ver + 1))
              ce_back=$(mktemp) || exit 1
              sed "s/^\([[:space:]]*config_version:[[:space:]]*\)[0-9]\{1,9\}[[:space:]]*$/\1$ce_back_ver/" "$ce_save" > "$ce_back"
              if ce_put "$ce_back"; then rm -f -- "$ce_back"; ce_reload "$ce_back_ver"; echo "rolledback=$ce_back_ver"; echo "rolled back to $ce_save (config_version $ce_back_ver)" >&2; exit 4; fi
              rm -f -- "$ce_back" /etc/pve/corosync.conf.new
            fi
            echo "quorum lost: restore $ce_save by hand, config_version above $ce_new_ver" >&2
            exit 5 ;;
        """;

    /// <summary>Templates placed in the script.</summary>
    private static string WithCorosync(string script) => script.Replace("@COROSYNCCOMMANDS@",
        CorosyncCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("@COROMAX1@", (CorosyncConfMaxBytes + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@COROMAX@", CorosyncConfMaxBytes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@COROWAIT@", CorosyncApplySeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("\n", "\n  ", StringComparison.Ordinal), StringComparison.Ordinal);
}
