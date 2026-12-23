namespace Entities.Services;

/// <summary>
///     Alma, Rocky and RHEL: the QEMU agent blocks <c>guest-exec</c> and <c>guest-exec-status</c> by default (blacklist
///     <c>BLACKLIST_RPC</c> of <c>/etc/sysconfig/qemu-ga</c>, or <c>--block-rpcs</c> / <c>--allow-rpcs</c> in <c>FILTER_RPC_ARGS</c> of recent
///     versions), and wilco then reads nothing in the VM. <see cref="UnblockScript" /> is the only text that fixes it: it goes into the
///     cloud-init snippet of new VMs (<see cref="NodeSshRules.AgentSnippet" />) and, as is, into the command to copy for an existing VM
///     (<see cref="ManualCommand" />). It only touches these two commands (<c>guest-file-*</c> stay blocked), does nothing without this
///     file (Debian and Ubuntu unchanged), keeps a <c>.wilco-bak</c> copy and only restarts the agent if the file has changed.
///     Pure ASCII, without apostrophe (the snippet goes between apostrophes in the node script); tested on real files.
/// </summary>
public static class QemuGaRules
{
    /// <summary>File read by the systemd unit of the agent on the Red Hat family.</summary>
    public const string SysconfigPath = "/etc/sysconfig/qemu-ga";

    /// <summary>Environment variable that replaces <see cref="SysconfigPath" /> (tests) and, when set, prevents the agent restart.</summary>
    public const string PathVariable = "QGA_SYSCONFIG";

    /// <summary>Where the cloud-init snippet puts the script in the VM.</summary>
    public const string VmScriptPath = "/usr/local/sbin/wilco-qga-exec";

    /// <summary>Terminator of the text pasted into the VM terminal.</summary>
    private const string Terminator = "WILCO_QGA";

    /// <summary>
    ///     sh script of the VM (lines without tab, without empty line or apostrophe). Blacklist: <c>guest-exec</c> and
    ///     <c>guest-exec-status</c> are removed from it; non-empty whitelist: they are added to it. Values quoted or not.
    /// </summary>
    public const string UnblockScript =
        """
        f=${QGA_SYSCONFIG:-/etc/sysconfig/qemu-ga}
        [ -f "$f" ] || exit 0
        p="$f.wilco-awk"
        cat > "$p" <<\WILCO_AWK
        function drop(list,   n, a, i, out) {
          n = split(list, a, ",")
          out = ""
          for (i = 1; i <= n; i++)
            if (a[i] != "" && a[i] != "guest-exec" && a[i] != "guest-exec-status")
              out = out (out == "" ? "" : ",") a[i]
          return out
        }
        function add(list,   n, a, i, ex, st, out) {
          if (list == "") return list
          n = split(list, a, ",")
          for (i = 1; i <= n; i++) {
            if (a[i] == "guest-exec") ex = 1
            if (a[i] == "guest-exec-status") st = 1
          }
          out = list
          if (!ex) out = out ",guest-exec"
          if (!st) out = out ",guest-exec-status"
          return out
        }
        /^[ \t]*(BLACKLIST_RPC|FILTER_RPC_ARGS)=/ {
          line = $0
          out = ""
          while (match(line, /(BLACKLIST_RPC=|--blacklist=|--block-rpcs=|--allow-rpcs=)[\"\047]?[a-z0-9,-]*/)) {
            seg = substr(line, RSTART, RLENGTH)
            out = out substr(line, 1, RSTART - 1)
            line = substr(line, RSTART + RLENGTH)
            eq = index(seg, "=")
            name = substr(seg, 1, eq - 1)
            val = substr(seg, eq + 1)
            q = ""
            if (val ~ /^[\"\047]/) { q = substr(val, 1, 1); val = substr(val, 2) }
            out = out name "=" q (name == "--allow-rpcs" ? add(val) : drop(val))
          }
          print out line
          next
        }
        { print }
        WILCO_AWK
        awk -f "$p" "$f" > "$f.wilco-new" || { rm -f "$p" "$f.wilco-new"; exit 1; }
        rm -f "$p"
        if cmp -s "$f" "$f.wilco-new"; then rm -f "$f.wilco-new"; exit 0; fi
        cp -p "$f" "$f.wilco-bak"
        cat "$f.wilco-new" > "$f"
        rm -f "$f.wilco-new"
        [ -n "${QGA_SYSCONFIG:-}" ] || systemctl restart qemu-guest-agent
        echo "wilco: guest-exec allowed in $f"
        """;

    /// <summary>The script with \n line endings, whatever the compilation platform.</summary>
    public static string Script => UnblockScript.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>
    ///     Command to copy and run in an existing VM (root): the script pasted into <c>sh -s</c>. Nothing is run remotely by
    ///     wilco; the user reads it then runs it themselves.
    /// </summary>
    public static string ManualCommand => $"sudo sh -s <<\\{Terminator}\n{Script}\n{Terminator}\n";

    /// <summary>"write_files" part of the snippet: the script, indented by six spaces under a literal YAML block.</summary>
    public static string WriteFilesBlock() =>
        "write_files:\n"
        + $"  - path: {VmScriptPath}\n"
        + "    permissions: \"0755\"\n"
        + "    content: |\n"
        + string.Concat(Script.Split('\n').Select(l => "      " + l + "\n"));
}
