using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Free-form command in a VM or a container (MCP tool run_guest_command): "guest-run ct|vm&lt;n&gt;:&lt;s&gt;:&lt;bytes&gt;:&lt;base64&gt;".
///     Argument checked again by the script (form, hard bounds, guest of this node); the command, decoded into a variable, is passed
///     as a single argument of <c>/bin/sh -c</c> in the guest (encoded PowerShell for a Windows VM): the node's shell never
///     interprets it. Never on the node itself. Output written to a temporary file (never a pipe: a process left in the background
///     would keep it open), bounded, then three lines: started or not (guest absent from this node, silent QEMU agent: nothing is
///     started), bytes received, exit code.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>Cases added to those of the packages in the script's "case".</summary>
    public const string GuestRunCommands =
        """

                          # guest-run, a free command in a VM (QEMU agent) or a container (pct exec), never on the node itself.
                          guest-run) [ ${#arg} -le @GRMAXARG@ ] || refuse
                            printf '%s' "$arg" | LC_ALL=C grep -Eq '^(ct|vm)[1-9][0-9]{2,8}:[1-9][0-9]{0,2}:[1-9][0-9]{0,6}:[A-Za-z0-9+/]+={0,2}$' || refuse
                            gr_place=${arg%%:*}; gr_rest=${arg#*:}; gr_t=${gr_rest%%:*}; gr_rest=${gr_rest#*:}; gr_max=${gr_rest%%:*}; gr_b64=${gr_rest#*:}
                            gr_vm=${gr_place#??}
                            [ "$gr_t" -le @GRMAXSECONDS@ ] && [ "$gr_max" -le @GRMAXOUTPUT@ ] || refuse
                            gr_cmd=$(printf '%s' "$gr_b64" | base64 -d 2>/dev/null) || refuse
                            [ -n "$gr_cmd" ] || refuse
                            # Output to a temporary file, never a pipe: a process left in the background (cmd &) keeps a pipe open forever.
                            gr_out=$(mktemp); trap 'rm -f "$gr_out"' EXIT; gr_rc=0; gr_launched=1
                            # No file-size limit for a container: pct exec passes it to the command, which then could not write a file of its own.
                            case "$gr_place" in
                              ct*) if [ -f "/etc/pve/nodes/$node/lxc/$gr_vm.conf" ]; then
                                     LC_ALL=C timeout -k 5 "$gr_t" pct exec "$gr_vm" -- /bin/sh -c "$gr_cmd" </dev/null >"$gr_out" 2>&1 || gr_rc=$?
                                   else echo "maint: CT $gr_vm absent from $node" >"$gr_out"; gr_rc=3; gr_launched=0; fi ;;
                              vm*) # Disk bound for the node-side writer (qm_out): blocks of 512 bytes; bash counts 1024, still bounded.
                                   ulimit -f $((gr_max / 512 + 2)) 2>/dev/null || true
                                   if ! [ -f "/etc/pve/nodes/$node/qemu-server/$gr_vm.conf" ]; then echo "maint: VM $gr_vm absent from $node" >"$gr_out"; gr_rc=3; gr_launched=0
                                   elif ! timeout -k 5 10 qm guest cmd "$gr_vm" ping >/dev/null 2>&1; then echo "maint: QEMU guest agent of VM $gr_vm not answering" >"$gr_out"; gr_rc=125; gr_launched=0
                                   elif win_guest "$gr_vm"; then win_exec "$gr_vm" "$gr_t" "$(printf '%s' "$gr_cmd" | ps_enc)" </dev/null >"$gr_out" 2>&1 || gr_rc=$?
                                   else { timeout -k 5 $((gr_t + 10)) qm guest exec "$gr_vm" --timeout "$gr_t" -- /bin/sh -c "$gr_cmd" </dev/null | qm_out; } >"$gr_out" 2>&1 || gr_rc=$?; fi ;;
                            esac
                            head -c "$gr_max" "$gr_out"
                            printf '\nwilco-launched=%s\nwilco-bytes=%s\nwilco-exit=%s\n' "$gr_launched" "$(wc -c <"$gr_out" | tr -d ' ')" "$gr_rc"
                            rm -f "$gr_out" ;;
        """;

    /// <summary>Script template: its cases follow those of the packages (added afterwards by WithPackages).</summary>
    private static string WithGuestRun(string script) => script
        .Replace("@PKGCOMMANDS@", "@PKGCOMMANDS@" + GuestRunCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("@GRMAXARG@", GuestCommandRules.MaxArgument.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@GRMAXSECONDS@", GuestCommandRules.MaxSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@GRMAXOUTPUT@", GuestCommandRules.MaxOutputBytes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            StringComparison.Ordinal);
}
