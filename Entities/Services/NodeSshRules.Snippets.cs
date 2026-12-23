namespace Entities.Services;

/// <summary>
///     QEMU agent in new VMs: "snippet-agent &lt;storage&gt;" writes on the node a cloud-init snippet with fixed content (nothing comes
///     from the user), in a storage that accepts the "snippets" content. New VM adds it as "cicustom: vendor=" to VMs created from a
///     cloud-init template (<see cref="AgentSnippetRules" />): the QEMU agent is installed and started at first boot. Vendor data
///     merges with Proxmox's: account, SSH keys and IP remain.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that installs the QEMU agent snippet.</summary>
    public const int AgentSnippetSince = 28;

    /// <summary>Script version whose snippet also unblocks guest-exec on Alma, Rocky and RHEL (<see cref="QemuGaRules" />); not yet installed on the nodes, like 29.</summary>
    public const int AgentSnippetQgaSince = 29;

    /// <summary>Name of the file placed in the "snippets" folder of the storage.</summary>
    public const string AgentSnippetFile = "wilco-agent.yaml";

    /// <summary>
    ///     Content of the snippet, in pure ASCII (it goes into the VM), without apostrophes (strings between apostrophes in the script):
    ///     the qemu-guest-agent package installed, the service started, then (Alma, Rocky, RHEL) guest-exec unblocked in
    ///     /etc/sysconfig/qemu-ga by <see cref="QemuGaRules.UnblockScript" />, which does nothing without that file (Debian and Ubuntu
    ///     unchanged).
    /// </summary>
    public static string AgentSnippet { get; } =
        "#cloud-config\n"
        + "packages:\n"
        + "  - qemu-guest-agent\n"
        + QemuGaRules.WriteFilesBlock()
        + "runcmd:\n"
        + "  - [systemctl, enable, --now, qemu-guest-agent]\n"
        + $"  - [sh, {QemuGaRules.VmScriptPath}]\n";

    /// <summary>
    ///     Case placed in the script's "case": storage checked (Proxmox identifier), then accepted only if it takes the "snippets"
    ///     content on this node (code 3 otherwise); file written alongside then renamed. Messages in ASCII.
    /// </summary>
    public const string SnippetCommands =
        """
        snippet-agent) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}$' || refuse
                    pvesm status --content snippets 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$arg" || { echo "storage $arg: no snippets content on $node" >&2; exit 3; }
                    snippet=$(pvesm path "$arg:snippets/@SNIPPETFILE@")
                    mkdir -p "$(dirname "$snippet")"
                    printf '%s\n' @SNIPPETLINES@ > "$snippet.new"
                    mv -f "$snippet.new" "$snippet"
                    echo "snippet=$arg:snippets/@SNIPPETFILE@" ;;
        """;

    /// <summary>First version of the script that writes and removes a VM's free-form user-data ("snippet-user", "snippet-user-remove").</summary>
    public const int UserDataSince = 56;

    /// <summary>
    ///     Cases of the free-form user-data ("snippet-user", "snippet-user-remove"): argument "storage:n" checked again (Proxmox
    ///     identifier, VM number), exact form of the line received; storage accepted only if it already takes the "snippets" content on
    ///     this node (code 3 otherwise, never enabled here); fixed file name "wilco-&lt;n&gt;-user.yaml". "snippet-user": VM of this node,
    ///     content read in base64 on standard input (bounded, base64 alphabet only), decoded into a file (never interpreted by the
    ///     shell), refused if empty, too long or without "#cloud-config" on the first line, written alongside then renamed, mode 600;
    ///     returns its fingerprint. "snippet-user-remove": that file only removed.
    ///     Messages in ASCII.
    /// </summary>
    public const string UserDataCommands =
        """
          snippet-user) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[1-9][0-9]{2,8}$' || refuse
                    [ "${SSH_ORIGINAL_COMMAND:-}" = "snippet-user $arg" ] || refuse
                    ud_st=${arg%%:*}; ud_vm=${arg#*:}
                    [ -f "/etc/pve/nodes/$node/qemu-server/$ud_vm.conf" ] || { echo "VM $ud_vm absent from $node" >&2; exit 3; }
                    pvesm status --content snippets 2>/dev/null | awk 'NR > 1 { print $1 }' | grep -qxF "$ud_st" || { echo "storage $ud_st: no snippets content on $node" >&2; exit 3; }
                    ud_b64=$(head -c @UDMAXB64READ@ | tr -d '\r\n')
                    [ -n "$ud_b64" ] && [ ${#ud_b64} -le @UDMAXB64@ ] || refuse
                    case "$ud_b64" in *[!A-Za-z0-9+/=]*) refuse ;; esac
                    ud_file=$(pvesm path "$ud_st:snippets/wilco-$ud_vm-user.yaml")
                    mkdir -p "$(dirname "$ud_file")"
                    ud_new="$ud_file.new"
                    printf '%s' "$ud_b64" | base64 -d > "$ud_new" 2>/dev/null || { rm -f -- "$ud_new"; refuse; }
                    if [ ! -s "$ud_new" ] || [ "$(wc -c < "$ud_new")" -gt @UDMAX@ ] || [ "$(head -n 1 "$ud_new" | tr -d '\r')" != '#cloud-config' ]; then
                      rm -f -- "$ud_new"; echo "refused: not a cloud-config user-data" >&2; exit 3; fi
                    chmod 600 "$ud_new"
                    mv -f -- "$ud_new" "$ud_file"
                    echo "sha256=$(sha256sum "$ud_file" | cut -d ' ' -f 1)"
                    echo "snippet=$ud_st:snippets/wilco-$ud_vm-user.yaml" ;;
          snippet-user-remove) printf '%s' "$arg" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}:[1-9][0-9]{2,8}$' || refuse
                    [ "${SSH_ORIGINAL_COMMAND:-}" = "snippet-user-remove $arg" ] || refuse
                    ud_st=${arg%%:*}; ud_vm=${arg#*:}
                    ud_file=$(pvesm path "$ud_st:snippets/wilco-$ud_vm-user.yaml")
                    if [ -e "$ud_file" ]; then rm -f -- "$ud_file"; echo "removed=$ud_st:snippets/wilco-$ud_vm-user.yaml"
                    else echo "absent=$ud_st:snippets/wilco-$ud_vm-user.yaml"; fi ;;
        """;

    /// <summary>Templates of the snippets placed in the script.</summary>
    private static string WithSnippets(string script) => script
        .Replace("@SNIPPETCOMMANDS@", (SnippetCommands + "\n" + UserDataCommands).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("@UDMAXB64READ@", (CloudInitUserDataRules.ScriptMaxBase64 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@UDMAXB64@", CloudInitUserDataRules.ScriptMaxBase64.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@UDMAX@", CloudInitUserDataRules.ScriptMaxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            StringComparison.Ordinal)
        .Replace("@SNIPPETFILE@", AgentSnippetFile, StringComparison.Ordinal)
        .Replace("@SNIPPETLINES@", string.Join(' ', AgentSnippet.TrimEnd('\n').Split('\n').Select(l => $"'{l}'")), StringComparison.Ordinal);
}
