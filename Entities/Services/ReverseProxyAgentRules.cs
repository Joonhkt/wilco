using System.Security.Cryptography;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>What prevents "Install the write account" on a reverse proxy through the guest agent, before or after the launch.</summary>
public enum ReverseProxyAgentRefusal
{
    None,

    /// <summary>No VM is known at the address of the proxy: not in a managed datacenter, or its address is not read.</summary>
    NoVm,

    /// <summary>Container or template: no QEMU agent.</summary>
    NotVm,

    /// <summary>VM stopped.</summary>
    Stopped,

    /// <summary>The QEMU agent does not answer (option off, agent absent or silent).</summary>
    AgentSilent,

    /// <summary>Windows VM: the command is an sh command.</summary>
    Windows,

    /// <summary>Traefik: static configuration unreadable by the agent or without providers.file.directory.</summary>
    NoDirectory,

    /// <summary>The account does not exist and could not be created (code 42).</summary>
    NoAccount,

    /// <summary>sudo or visudo absent (code 43): nothing is changed.</summary>
    NoSudo,

    /// <summary>visudo refuses the rules (code 44): /etc/sudoers.d is not touched.</summary>
    SudoRejected,

    /// <summary>Reading of a HAProxy: the read account, its key or its right to read the file could not be set (code 46).</summary>
    ReadFailed,

    /// <summary>HAProxy file which, links followed, is not an ordinary ".cfg" file under /etc/haproxy/ (code 47): nothing is changed.</summary>
    PathRefused,

    /// <summary>
    ///     Directory of the proxy files (Traefik: providers.file.directory; HAProxy: that of the file) which, links followed, is not
    ///     under /etc/traefik/ or /etc/haproxy/, is not owned by root or is writable by group or others, itself or a parent (code 48):
    ///     nothing is changed.
    /// </summary>
    DirectoryUnsafe,

    /// <summary>Autre code de sortie non nul.</summary>
    Failed
}

/// <summary>
///     "Install the write account" of a reverse proxy: like the automatic connection of a Docker host (<see cref="DockerAgentRules" />),
///     wilco runs in the VM of the proxy server, as root through the QEMU agent, what the "Prepare the proxy server" help has you paste: the
///     account, the current wilco public key in its authorized_keys (the old wilco key removed, the others kept), the sudo rules
///     of the help for this proxy (<see cref="Sudoers" />), checked by visudo before being set. No right beyond the help.
/// </summary>
public static class ReverseProxyAgentRules
{
    public const int NoAccountExit = DockerAgentRules.NoAccountExit;
    public const int NoSudoExit = DockerAgentRules.NoSudoExit;
    public const int SudoRejectedExit = 44;

    /// <summary>Exit code of the command to paste for Traefik: no <c>providers.file.directory</c> directory in the static configuration (nothing is
    /// changed).</summary>
    public const int NoDirectoryExit = 45;

    /// <summary>Exit code of the read part (HAProxy): read account, restricted key or right to read the file not set.</summary>
    public const int ReadExit = 46;

    /// <summary>Exit code of a root script, <c>put</c>: content larger than the bound written in the script (nothing is changed).</summary>
    public const int TooLargeExit = 8;

    /// <summary>Default bound of a file written by a root script (KB), when the <see cref="Entities.Settings.ReverseProxySettings.WriteMaxKiB" />
    /// setting is not passed.</summary>
    public const int DefaultWriteMaxKiB = 1024;

    /// <summary>Location of the Traefik directory in the sudo rule of a command to paste: the server replaces it with the one it reads itself.</summary>
    public const string DirectoryToken = "@DIR@";

    /// <summary>
    ///     Sudo rule of the help for this proxy, on one line, without wildcard on a path or an option: the only root script of this instance
    ///     (<see cref="HelperPath" />), which itself checks its arguments, its directory and its file at each call (Traefik:
    ///     <see cref="TraefikHelper" />; HAProxy: <see cref="HaproxyHelper" />, reload included). Null if a path, the account or
    ///     the label is not safe (they go into the rule or the script).
    /// </summary>
    public static string? Sudoers(string? user, ReverseProxyKind kind, string? haproxyConfig, string? tag) =>
        !ReverseProxySiteValidator.IsSshUser(user) || !IsTag(tag) || (kind == ReverseProxyKind.HaProxy && !ReverseProxyValidator.IsHaproxyConfigPath(haproxyConfig))
            ? null
            : $"{user!.Trim()} ALL=(root) NOPASSWD: {HelperPath(tag!)}";

    /// <summary>Directory of the wilco root scripts on a proxy (owned by root, not writable by group or others, parents included).</summary>
    public const string HelperDirectory = "/usr/local/lib/" + Constants.Product.Id;

    /// <summary>Root script of this instance (Traefik sites or haproxy.cfg): the only command of its sudo rule.</summary>
    public static string HelperPath(string tag) => $"{HelperDirectory}/proxy-{tag}";

    /// <summary>Label of an instance on a proxy: 12 lowercase hexadecimal digits.</summary>
    public static bool IsTag(string? tag) => tag is { Length: 12 } && tag.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>
    ///     Label of this instance on a proxy: the first 12 hexadecimal digits of the SHA-256 of the proxy identifier in its database
    ///     (drawn at random when it is created); it does not change when the maintenance key is deleted then recreated. It names the key set
    ///     (<see cref="InstanceComment" />), the sudo file (<see cref="SudoersFile" />) and the root script (<see cref="HelperPath" />): Lab and
    ///     prod served by the same proxy neither replace nor erase each other. Null without an identifier.
    /// </summary>
    public static string? InstanceTag(string? proxyId) =>
        string.IsNullOrWhiteSpace(proxyId) ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(proxyId.Trim())))[..12];

    /// <summary>
    ///     Text of the root script of the Traefik sites (one line per item), directory and static configuration fixed inside: arguments
    ///     checked first (<c>gate</c>, <see cref="GateLines" />; <c>static</c>, or <c>read|put|rm</c> and a site key, nothing else), then the directory and that of the
    ///     static configuration checked again at each call (<see cref="DirectoryGuard" />); read refused on a link; write read from
    ///     stdin by <c>head -c</c>, bounded (<see cref="BoundedRead" />, never a path opened by root), 0644 temporary file then <c>mv -fT</c>
    ///     (never into a directory); removal
    ///     by <c>rm -f</c> (a link is removed, not followed). Absent: exit 3. Null if a path is not safe.
    /// </summary>
    public static IReadOnlyList<string>? TraefikHelper(string? staticConfig, string? directory, int maxKiB = DefaultWriteMaxKiB) =>
        ReverseProxyValidator.IsTraefikStaticConfigPath(staticConfig) && ReverseProxyValidator.IsTraefikFilesDirectory(directory)
            ? HelperLines(staticConfig!.Trim(), directory!.Trim().TrimEnd('/'), maxKiB)
            : null;

    /// <summary>
    ///     Bounded read of stdin into <paramref name="file" /> (a shell word): at most the bound plus one byte through <c>head -c</c>, then refusal
    ///     beyond (file removed, message, exit <see cref="TooLargeExit" />); an endless input does not fill the disk.
    /// </summary>
    private static string BoundedRead(string file, int maxKiB)
    {
        var max = (long)Math.Clamp(maxKiB, 1, 1 << 20) * 1024;
        return $"head -c {max + 1} > {file}" + " || { rm -f -- " + file + "; exit 1; }; " +
               $"[ $(wc -c < {file}) -le {max} ] || {{ rm -f -- {file}; echo {Quote(F(Messages.ProxyAgent_TooLarge, maxKiB))} >&2; exit {TooLargeExit}; }}";
    }

    /// <summary>
    ///     <c>gate</c>, the forced command of the write key (<see cref="KeyScript" />): compares the order of the SSH session with those of wilco
    ///     (<paramref name="orders" />, then <c>put</c> with the arguments <paramref name="put" />, its content in the order or on stdin) and runs
    ///     its own words, through sudo; nothing of the order is ever given to a shell. Any other order: exit
    ///     <see cref="ReverseProxyEditRules.GateExit" />.
    /// </summary>
    private static IReadOnlyList<string> GateLines(IEnumerable<string> orders, string arguments, string put) =>
    [
        """if [ "$#:${1-}" = 1:gate ]; then""",
        """  x=${SSH_ORIGINAL_COMMAND-}; case $x in *[[:cntrl:]]*) x= ;; esac; x=$(printf %s "$x" | tr -d "'")""",
        """  t=${0##*/proxy-}; u='sudo -n '; [ "$(id -u)" != 0 ] || u=""",
        $"  g=\"$u{HelperDirectory}/proxy-$t\"",
        """  run() { if [ -z "$u" ]; then exec "$0" "$@"; else exec sudo -n "$0" "$@"; fi; }""",
        "  case $x in",
        .. orders,
        """    *" | $g put "*)""",
        """      a=${x##*" | $g put "}; i=${x%" | $g put $a"}; """ + arguments,
        "      case $i in",
        """        'IFS= read -r line && printf %s "$line" | base64 -d')""",
        $"          IFS= read -r i || exit 1; printf %s \"$i\" | base64 -d | run put {put}; exit ;;",
        """        "printf %s "*" | base64 -d")""",
        """          i=${i#"printf %s "}; i=${i%" | base64 -d"}""",
        $"          case $i in ''|*[!A-Za-z0-9+/=]*) ;; *) printf %s \"$i\" | base64 -d | run put {put}; exit ;; esac ;;",
        "      esac ;;",
        "  esac",
        $"  echo '{Product.Id}: this account only takes the orders of {Product.Id}' >&2; exit {ReverseProxyEditRules.GateExit}",
        "fi"
    ];

    private static IReadOnlyList<string> HelperLines(string staticConfig, string directory, int maxKiB)
    {
        const string letters = "abcdefghijklmnopqrstuvwxyz0123456789";
        var site = ReverseProxyEditRules.ServicePrefix;
        return
        [
            "#!/bin/sh",
            $"# {Constants.Product.Id} : sites Traefik (Connecter)",
            "PATH=/usr/sbin:/usr/bin:/sbin:/bin; LC_ALL=C; export PATH LC_ALL; umask 022",
            $"d={Quote(directory)}; s={Quote(staticConfig)}",
            .. GateLines(
            [
                """    "$g static") run static ;;""",
                """    "$g read "*) run read "${x#"$g read "}" ;;""",
                """    "$g rm "*) run rm "${x#"$g rm "}" ;;"""
            ], "b=${a##* }", "\"$a\""),
            "case \"$#:${1-}\" in 1:static) f=$s ;; " +
            $"2:read|2:put|2:rm) k=$2; case \"$k\" in ''|[!{letters}]*|*[!{letters}_-]*) exit 2 ;; esac; [ ${{#k}} -le {ReverseProxySiteValidator.SiteKeyMax} ] || exit 2; " +
            $"f=\"$d/{site}$k.yml\"; t=\"$d/.{site}$k.yml.tmp\" ;; *) exit 2 ;; esac",
            GuardFunction.TrimEnd(),
            GuardCall("\"$d\"", TraefikBound) + GuardCall("\"${s%/*}\"", TraefikBound).TrimEnd(),
            "case $1 in",
            "static|read) [ -e \"$f\" ] || [ -L \"$f\" ] || exit 3; [ ! -L \"$f\" ] && [ -f \"$f\" ] || exit 4; exec cat -- \"$f\" ;;",
            "put) rm -f -- \"$t\" || exit 1; " + BoundedRead("\"$t\"", maxKiB) + "; chmod 0644 -- \"$t\" && mv -fT -- \"$t\" \"$f\" || { rm -f -- \"$t\"; exit 1; } ;;",
            "rm) rm -f -- \"$f\" ;;",
            "esac"
        ];
    }

    /// <summary>
    ///     Text of the root script of HAProxy (one line per item), file fixed inside: <c>gate</c> (<see cref="GateLines" />), <c>read</c>,
    ///     <c>status</c> (HAProxy stopped: exit <see cref="ReverseProxyEditRules.StoppedExit" />) or <c>put</c> (otherwise exit 2); at each call, the directory checked again (<see cref="DirectoryGuard" />, exit 48) and the file refused if it is a link,
    ///     not an ordinary file, not owned by root or writable by group or others (exit 4; absent: 3). <c>read</c>: <c>cat</c>.
    ///     <c>put</c>: exclusive lock (<c>flock</c> on <see cref="LockSuffix" />, not obtained: exit
    ///     <see cref="ReverseProxyEditRules.LockedExit" />) until the reload, stdin read (bounded, <see cref="BoundedRead"
    ///     />) into the new version (fixed name, first a <c>cp -p</c> of the file: same owner, rights and ACL),
    ///     <c>haproxy -c</c> on it (refused: removed, exit <see cref="ReverseProxyEditRules.CheckExit" />),
    ///     the old one kept (fixed name), the new one put in place by <c>mv -fT</c>, reload proven (<see cref="HaproxyReload" />); not proven:
    ///     the old one put back and reloaded (exit <see cref="ReverseProxyEditRules.RestoredExit" />, otherwise
    ///     <see cref="ReverseProxyEditRules.RestoreFailedExit" />). Null if the path is not safe.
    /// </summary>
    public static IReadOnlyList<string>? HaproxyHelper(string? config, int maxKiB = DefaultWriteMaxKiB) =>
        ReverseProxyValidator.IsHaproxyConfigPath(config) ? HaproxyLines(config!.Trim(), maxKiB) : null;

    /// <summary>Write lock of haproxy.cfg, next to the file (checked root-owned directory): common to all the instances that write it.</summary>
    public const string LockSuffix = ".wilco-lock";

    private static IReadOnlyList<string> HaproxyLines(string config, int maxKiB) =>
    [
        "#!/bin/sh",
        $"# {Constants.Product.Id} : haproxy.cfg (Connecter)",
        "PATH=/usr/sbin:/usr/bin:/sbin:/bin; LC_ALL=C; export PATH LC_ALL; umask 077",
        $"c={Quote(config)}; n=\"$c{ReverseProxyEditRules.NewSuffix}\"; p=\"$c{ReverseProxyEditRules.PreviousSuffix}\"; o=0",
        .. GateLines(
        [
            """    "$g read") run read ;;""",
            """    "$g status") run status ;;""",
            // Read account = write account: the order of a read (ReverseProxyValidator.ReadCommand).
            """    "cat -- $c"|"cat $c") exec cat -- "$c" ;;"""
        ], "b=${a##* }; a=${a% *}", "\"$a\" \"$b\""),
        // put <empreinte SHA-256 du fichier lu par wilco> <attente du verrou, 1 à 99 s> (ReverseProxyEditRules.HaproxyPut).
        "case \"$#:${1-}\" in 1:read|1:status) ;; 3:put) h=$2 w=$3; case $w in [1-9]|[1-9][0-9]) ;; *) exit 2 ;; esac; " +
        "case $h in *[!0-9a-f]*) exit 2 ;; esac; [ ${#h} -eq 64 ] || exit 2 ;; *) exit 2 ;; esac",
        GuardFunction.TrimEnd(),
        GuardCall("\"${c%/*}\"", HaproxyBound).TrimEnd(),
        "[ -e \"$c\" ] || [ -L \"$c\" ] || exit 3; [ ! -L \"$c\" ] && [ -f \"$c\" ] && wm=$(stat -c '%u %a %g' -- \"$c\") || exit 4; set -- \"$1\" $wm",
        "[ \"$2\" = \"$o\" ] && [ $((0$3 & 18)) -eq 0 ] || exit 4; [ \"$1\" = read ] && exec cat -- \"$c\"",
        $"[ \"$1\" = status ] && {{ systemctl is-active --quiet haproxy && exit 0; exit {ReverseProxyEditRules.StoppedExit}; }}",
        $"exec 9> \"$c{LockSuffix}\" || exit 1; flock -w \"$w\" 9 || exit {ReverseProxyEditRules.LockedExit}",
        // Under the lock: is the file still the one wilco read? Otherwise its content, built on the old one, would erase what another instance has just written.
        $"[ \"$(sha256sum < \"$c\")\" = \"$h  -\" ] || {{ echo {Quote(Messages.ProxyAgent_ConfigChanged)} >&2; exit {ReverseProxyEditRules.ChangedExit}; }}",
        // cp -p first, then the content: owner, rights and ACL (the read account's) follow the file.
        "rm -f -- \"$n\" && cp -p -- \"$c\" \"$n\" || exit 1; " + BoundedRead("\"$n\"", maxKiB),
        // Filter before haproxy -c (lua-load runs as soon as it is read): the lines that are not wilco's, each with the header of its section,
        // identical and in the same order; only wilco lines, in their place, come in or go out (ReverseProxyEditRules.HaproxyForeignLine).
        // ERE as literal expressions (/…/, same meaning as -v: "\t" is a tab there for mawk as for gawk), program without superfluous
        // spaces: the installation of the script stays under the 4,096 bytes of an agent command.
        $"awk -v m={Quote(Messages.ProxyAgent_LineRefused)} " +
        // Breakage RPCF/RPCG: a wilco acl added (absent from the old file) of which a name is a word (lowercase, without quotes, :port or
        // final ".") of an acl or a use_backend that is not wilco's (up to the comment) is refused, like Error_ProxySite_HostTaken on
        // screen; a wilco use_backend before a hand-written use_backend (same section) too (ReverseProxyEditRules.HaproxyTakenAcl,
        // HaproxyScan). server of a wilco backend of the file read: its removal, or keeping it identical, always permitted (s).
        Quote($"FNR==1{{h=\"\";z=0;f=FILENAME==ARGV[1]}}{{sub(/\\r$/,\"\")}}$0~/{ReverseProxyEditRules.HaproxyBlankLine}/{{next}}" +
              $"$0~/{ReverseProxyEditRules.HaproxySectionLine}/{{h=$0;u=0;z=h~/{ReverseProxyEditRules.HaproxyBackendLine}/}}" +
              $"{{q=h\"\\n\"$0}}z&&(h==$0||$0~/{ReverseProxyEditRules.HaproxyServerLine}/||(f?(s[q]=$0~/{ReverseProxyEditRules.HaproxyOldServerLine}/):s[q])){{next}}" +
              $"$0~/{ReverseProxyEditRules.HaproxyRouteLine}/&&h~/{ReverseProxyEditRules.HaproxyFrontendLine}/" +
              "{if(f)a[$0];else if($1==\"acl\"){if(!($0 in a))for(k=5;k<=NF;k++){w=$k;sub(/[.]$/,\"\",w);if(w in t){q=h\"\\n\"$0\" / \"t[w];x=1;exit}}}else if(!u){u=1;r=$0};next}" +
              "f{o[++i]=q;if($1~/^(acl|use_backend)$/)for(k=3;k<=NF&&$k!~/^#/;k++){w=tolower($k);gsub(/[\"']/,\"\",w);sub(/:[0-9]+$/,\"\",w);sub(/[.]$/,\"\",w);t[w]=$0};next}" +
              "u&&$1==\"use_backend\"{q=h\"\\n\"r\" / \"$0;x=1;exit}" +
              "o[++j]!=q{if(o[j+1]==q)q=o[j];x=1;exit}" +
              "END{if(!x&&j<i){q=o[j+1];x=1}if(x){sub(/^[^\\n]*\\n/,\"\",q);print m\" : \"q>\"/dev/stderr\"}exit x}") +
        $" \"$c\" \"$n\" || {{ rm -f -- \"$n\"; exit {ReverseProxyEditRules.ForeignLineExit}; }}",
        $"haproxy -c -f \"$n\" || {{ rm -f -- \"$n\"; exit {ReverseProxyEditRules.CheckExit}; }}",
        .. HaproxyReload,
        "rm -f -- \"$p\" && cp -p -- \"$c\" \"$p\" && mv -fT -- \"$n\" \"$c\" || { rm -f -- \"$n\"; exit 1; }",
        $"reload && exit 0; cp -p -- \"$p\" \"$n\" && mv -fT -- \"$n\" \"$c\" && reload && exit {ReverseProxyEditRules.RestoredExit}; " +
        $"exit {ReverseProxyEditRules.RestoreFailedExit}"
    ];

    /// <summary>
    ///     <c>reload</c> of the HAProxy script: true only with a proof that the new file runs, because <c>systemctl reload</c> returns 0 even when the
    ///     new worker does not start. From 2.7 the master CLI answers "Success=0|1"; before (2.6), or without it, the proof is a new worker of the
    ///     master that stays (two looks, 2 s apart). No proof, or no answer in time: false.
    /// </summary>
    private static readonly string[] HaproxyReload =
    [
        "sock=/run/haproxy-master.sock",
        """ask() { [ -S "$sock" ] && echo "$1" | timeout "$2" perl -MIO::Socket::UNIX -e '$s=IO::Socket::UNIX->new($ARGV[0]) or exit 1; print $s scalar <STDIN>; shutdown $s,1; print while <$s>' "$sock" 2>/dev/null; }""",
        """kids() { cat "/proc/$m/task/$m/children" 2>/dev/null; }""",
        "reload() {",
        """  m=$(systemctl show -p MainPID --value haproxy 2>/dev/null); b=" $(kids) " """.TrimEnd(),
        """  if ask 'show proc' 3 | grep -q "^$m[[:space:]]*master[[:space:]]"; then""",
        "    a=$(ask reload 15) || return 1",
        """    case $a in Success=1*) return 0 ;; Success=0*) printf '%s\n' "$a" | grep ALERT >&2; return 1 ;; esac""",
        "  else timeout 20 systemctl reload haproxy || return 1; fi",
        "  l=; for i in 1 2 3 4 5 6; do sleep 2; y=; for k in $(kids); do",
        """    case $b in *" $k "*) continue ;; esac; case $l in *" $k "*) return 0 ;; esac; y="$y $k "; done; l=$y; done""",
        "  return 1",
        "}"
    ];

    /// <summary>/etc/sudoers.d file of this instance ("proxy" role, instance label): one per instance, never that of another.</summary>
    public static string SudoersFile(string tag) => $"/etc/sudoers.d/{Constants.Product.Id}-proxy-{tag}";

    /// <summary>Old file common to all instances (before the label): never touched, reported in the help.</summary>
    public const string LegacySudoersFile = "/etc/sudoers.d/" + Constants.Product.Id + "-proxy";

    /// <summary>Temporary file checked by visudo; "." in the name: sudo never reads it.</summary>
    public static string SudoersTemp(string tag) => $"/etc/sudoers.d/.{Constants.Product.Id}-proxy-{tag}.new";

    /// <summary>
    ///     Command run by the agent (<c>/bin/sh -c</c>, as root), for writing a HAProxy: the directory of the file checked by root
    ///     (<see cref="DirectoryGuard" />), sudo and visudo first (absent: nothing is changed), the account and its
    ///     group created if missing (without password, "*"), its key set by the account itself (<see cref="KeyScript" />), the root script
    ///     of the instance set (<see cref="HaproxyHelper" />), then the sudo rule (it alone) written to a temporary file, checked by
    ///     visudo and put in place, or removed. Null if the account, key, label or rule is missing.
    /// </summary>
    public static string? HaproxyCommand(string? user, string? publicKey, string? config, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        HaproxyParts(user, publicKey, config, tag, maxKiB) is { } parts ? JoinParts(parts) : null;

    /// <summary>
    ///     The agent commands in a single script (shown, pasted, recorded): one under the other, byte for byte as the agent
    ///     runs them; each stage keeps its "# n. …" line (<see cref="Number" />), no separate "for the screen" version.
    /// </summary>
    public static string JoinParts(IEnumerable<string> parts) => string.Join("\n", parts.Select(p => p.TrimEnd()));

    /// <summary>A stage of a readable script: its comment line (numbered at rendering, <see cref="Number" />) and its shell lines.</summary>
    private sealed record ScriptStep(string Comment, string Body);

    /// <summary>
    ///     Rendering of the agent commands (one per item): each stage preceded by "# n. comment", numbers running from one command to
    ///     the next, one instruction per line. This text is the one the agent runs, the window shows and you paste.
    /// </summary>
    private static IReadOnlyList<string> Number(IEnumerable<IReadOnlyList<ScriptStep>> parts)
    {
        var n = 0;
        return parts.Select(steps => string.Join("\n", steps.Select(s => $"# {++n}. {s.Comment}\n{s.Body.TrimEnd()}"))).ToList();
    }

    /// <summary>Account created if missing, with its group (like <see cref="DockerAgentRules.AccountStep" />), over several lines; otherwise exit
    /// <paramref name="exit" />.</summary>
    private static string Account(string login, int exit) =>
        $"id -u {login} >/dev/null 2>&1 || {{\n  getent group {login} >/dev/null 2>&1 || groupadd {login} >/dev/null 2>&1\n" +
        $"  useradd -m -g {login} -s /bin/sh -p '*' {login} >/dev/null 2>&1\n}} || exit {exit}";

    /// <summary>Lines of the root script written by <c>printf</c>, one per shell line (continued by "\\").</summary>
    private static string PrintfLines(IEnumerable<string> lines) => "printf '%s\\n' \\\n" + string.Join(" \\\n", lines.Select(l => "  " + Quote(l)));

    /// <summary>
    ///     The three stages of <see cref="HaproxyCommand" /> (<see cref="BuildSteps" />), run one after the other by the agent; null like it.
    ///     The root script is set in two stages (start, then what follows the check of the file): each under the 4,096 bytes of a command, longest
    ///     path included (breakage RPCF).
    /// </summary>
    public static IReadOnlyList<string>? HaproxyParts(string? user, string? publicKey, string? config, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        HaproxySteps(user, publicKey, config, tag, maxKiB) is { } steps ? Number(steps) : null;

    private static IReadOnlyList<IReadOnlyList<ScriptStep>>? HaproxySteps(string? user, string? publicKey, string? config, string? tag, int maxKiB) =>
        HaproxyHelper(config, maxKiB) is { } helper
            ? BuildSteps(user, publicKey, tag, Sudoers(user, ReverseProxyKind.HaProxy, config, tag), null,
                DirectoryGuard(Quote(config!.Trim()[..config.Trim().LastIndexOf('/')]), HaproxyBound), config.Trim()[..config.Trim().LastIndexOf('/')], helper,
                helper.ToList().FindIndex(l => l.StartsWith("[ \"$2\" = \"$o\"", StringComparison.Ordinal)))
            : null;

    /// <summary>
    ///     Like <see cref="HaproxyCommand" />, for Traefik: the directory read by the server, bounded to /etc/traefik/ then checked by root; the
    ///     root script of the instance set (<see cref="TraefikHelper" />); the sudo rule permits only it.
    /// </summary>
    public static string? TraefikCommand(string? user, string? publicKey, string? staticConfig, string? directory, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        TraefikParts(user, publicKey, staticConfig, directory, tag, maxKiB) is { } parts ? JoinParts(parts) : null;

    /// <summary>The three stages of <see cref="TraefikCommand" />, like <see cref="HaproxyParts" />: each under the 4,096 bytes, longest paths
    /// and account included (cut before the check of the folders, which holds with the end).</summary>
    public static IReadOnlyList<string>? TraefikParts(string? user, string? publicKey, string? staticConfig, string? directory, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        TraefikHelper(staticConfig, directory, maxKiB) is { } helper
            && BuildSteps(user, publicKey, tag, Sudoers(user, ReverseProxyKind.Traefik, null, tag), null, DirectoryGuard(Quote(directory!.Trim().TrimEnd('/')), TraefikBound),
                directory.Trim().TrimEnd('/'), helper,
                helper.ToList().FindIndex(l => l.StartsWith("wguard() {", StringComparison.Ordinal))) is { } steps
            ? Number(steps)
            : null;

    private static string? Build(string? user, string? publicKey, string? tag, string? sudoers, string? directoryFile, string guard, string folder,
        IReadOnlyList<string>? helper) =>
        BuildSteps(user, publicKey, tag, sudoers, directoryFile, guard, folder, helper) is { } steps ? JoinParts(Number(steps)) : null;

    /// <summary>
    ///     The stages of a write command, grouped by agent command: 1. checks (proxy directory, sudo and visudo, script
    ///     directory) then the root script set (without a sudo rule, it gives nothing: run by another account, it can write nothing); 2. the
    ///     account, its key and the sudo rule. A refusal of the first stage leaves the account and its key intact (breakage RPCD); the agent runs each
    ///     group under the length of a command (long script: its end in a separate group).
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<ScriptStep>>? BuildSteps(string? user, string? publicKey, string? tag, string? sudoers, string? directoryFile,
        string guard, string folder, IReadOnlyList<string>? helper, int split = 0)
    {
        if (!ReverseProxySiteValidator.IsSshUser(user) || !IsTag(tag) || KeyScript(publicKey, tag) is not { } key || string.IsNullOrWhiteSpace(sudoers)
            || sudoers.Contains('\n', StringComparison.Ordinal))
            return null;
        var login = user!.Trim();
        string file = SudoersFile(tag!), temp = SudoersTemp(tag!), product = Constants.Product.Id;
        // Traefik to paste: the directory is read first (not found: exit before any change), then the directory checked by root.
        var checks = new List<ScriptStep>();
        if (directoryFile is not null)
            checks.Add(new ScriptStep(F(Messages.ProxyScript_ReadFolder, directoryFile), DirectoryStep(directoryFile)));
        checks.Add(new ScriptStep(F(Messages.ProxyScript_CheckFolder, folder), guard));
        checks.Add(new ScriptStep(Messages.ProxyScript_CheckSudo, $"command -v sudo >/dev/null 2>&1 && command -v visudo >/dev/null 2>&1 || exit {NoSudoExit}"));
        List<IReadOnlyList<ScriptStep>> parts = [checks];
        if (helper is not null)
        {
            var setup = $"umask 022\nmkdir -p -- {HelperDirectory} 2>/dev/null\n" + GuardCall(Quote(HelperDirectory), HelperDirectory);
            var comment = F(Messages.ProxyScript_Helper, product, HelperPath(tag!));
            // Long script (HAProxy, Traefik through the agent): start written at stage 1, end appended at stage 2 (the temporary file, in the root-owned
            // directory checked at stage 1, must be there).
            if (split > 0 && split < helper.Count)
            {
                checks.Add(new ScriptStep(comment, setup + HelperHead(tag!, helper.Take(split))));
                parts.Add([new ScriptStep(F(Messages.ProxyScript_HelperEnd, HelperPath(tag!)), HelperTail(tag!, helper.Skip(split)))]);
            }
            else
                checks.Add(new ScriptStep(comment, setup + HelperStep(tag!, helper, directoryFile is not null)));
        }

        parts.Add(
        [
            new ScriptStep(F(Messages.ProxyScript_WriteAccount, login, product), Account(login, NoAccountExit) + $"\nsudo -H -u {login} sh -c {Quote(key)} || exit 1"),
            new ScriptStep(F(Messages.ProxyScript_Sudoers, HelperPath(tag!)),
                $"umask 0227\nprintf '%s\\n' {Quote(sudoers.Trim())} > {temp} &&\n  visudo -cf {temp} >/dev/null 2>&1 || {{ rm -f {temp}; exit {SudoRejectedExit}; }}\nmv -f {temp} {file}")
        ]);
        return parts;
    }

    /// <summary>
    ///     Installation of the root script of the instance (its directory already created and checked by <see cref="BuildSteps" />, before the
    ///     account and the key): the
    ///     text written to a temporary file, one line of the script per <c>printf</c> line (the directory read by the server put in place of
    ///     <see cref="DirectoryToken" /> for the command to paste), 0755, then put in place by <c>mv -fT</c>.
    /// </summary>
    private static string HelperHead(string tag, IEnumerable<string> lines)
    {
        var temp = $"{HelperDirectory}/.proxy-{tag}.new";
        return $"rm -f -- {temp}\n{PrintfLines(lines)} > {temp} || {{ rm -f -- {temp}; exit 1; }}";
    }

    /// <summary>End of the script appended to the temporary file of stage 1 (<see cref="HelperHead" />), which must be an ordinary file, then 0755
    /// and put in place.</summary>
    private static string HelperTail(string tag, IEnumerable<string> lines)
    {
        string path = HelperPath(tag), temp = $"{HelperDirectory}/.proxy-{tag}.new";
        return $"[ -f {temp} ] && [ ! -L {temp} ] || exit 1\n{PrintfLines(lines)} >> {temp} &&\n" +
               $"  chmod 0755 -- {temp} &&\n  mv -fT -- {temp} {path} || {{ rm -f -- {temp}; exit 1; }}";
    }

    private static string HelperStep(string tag, IReadOnlyList<string> lines, bool readDirectory)
    {
        string path = HelperPath(tag), temp = $"{HelperDirectory}/.proxy-{tag}.new";
        return $"rm -f -- {temp}\n{PrintfLines(lines)} > {temp} &&\n" +
               (readDirectory ? $"  sed -i \"s|{DirectoryToken}|$wd|g\" {temp} &&\n" : "") +
               $"  chmod 0755 -- {temp} &&\n  mv -fT -- {temp} {path} || {{ rm -f -- {temp}; exit 1; }}";
    }

    /// <summary>
    ///     Reading of the <c>providers.file.directory</c> directory in the YAML static configuration of Traefik by the root shell of the server:
    ///     safe absolute path (letters, digits, ". _ / -", without ".." or "//"), under /etc/traefik/, otherwise message and exit
    ///     <see cref="NoDirectoryExit" /> before any change. The directory stays in the variable <c>wd</c>.
    /// </summary>
    public static string DirectoryStep(string staticConfig) =>
        $"wf={Quote(staticConfig)}\n" +
        $"wd=$(awk {Quote(YamlDirectoryAwk)} < \"$wf\" 2>/dev/null)\n" +
        "wd=$(printf '%s' \"$wd\" | sed 's|/*$||')\n" +
        "printf '%s' \"$wd\" | grep -Eq '^/[A-Za-z0-9._/-]+$' || wd=\ncase \"$wd\" in *..*|*//*|*/./*|*/.) wd=;; esac\n" +
        $"case \"$wd\" in {TraefikBound}|{TraefikBound}/*) ;; *) wd=;; esac\n" +
        $"[ -n \"$wd\" ] || {{ echo {Quote(F(Messages.ProxyAgent_ManualNoDirectory, staticConfig))} >&2; exit {NoDirectoryExit}; }}\n";

    /// <summary>awk: value of <c>directory</c> under <c>providers › file</c> of a YAML (keys followed by their indentation, comments and quotes
    /// removed).</summary>
    private const string YamlDirectoryAwk =
        "{ l = $0; sub(/\\r$/, \"\", l); i = index(l, \" #\"); if (i > 0) l = substr(l, 1, i - 1); if (l ~ /^[ \\t]*$/ || l ~ /^[ \\t]*#/) next; " +
        "match(l, /^ */); ind = RLENGTH; c = index(l, \":\"); if (c == 0) next; k = tolower(substr(l, 1, c - 1)); gsub(/^[ \\t]+|[ \\t]+$/, \"\", k); " +
        "v = substr(l, c + 1); gsub(/^[ \\t\"\\047]+|[ \\t\"\\047]+$/, \"\", v); while (n > 0 && w[n] >= ind) n--; " +
        "if (k == \"directory\" && n >= 2 && key[n] == \"file\" && key[n - 1] == \"providers\" && v != \"\") { print v; exit } " +
        "if (v == \"\") { n++; w[n] = ind; key[n] = k } }";


    /// <summary>
    ///     Command to paste as root for Traefik, without the files directory: the server reads it itself from its static configuration
    ///     (<paramref name="staticConfig" />) and puts it into the root script; same sudo rule as <see cref="Sudoers" />. Not found: message,
    ///     nothing is changed.
    /// </summary>
    public static string? ManualTraefikCommand(string? user, string? publicKey, string? staticConfig, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        ReverseProxyValidator.IsTraefikStaticConfigPath(staticConfig)
        && Build(user, publicKey, tag, Sudoers(user, ReverseProxyKind.Traefik, null, tag), staticConfig!.Trim(), DirectoryGuard("\"$wd\"", TraefikBound),
            "providers.file.directory", HelperLines(staticConfig.Trim(), DirectoryToken, maxKiB)) is { } command
            ? Manual(command) : null;

    /// <summary>Bound of the Traefik directory (without trailing "/"): that of the wilco files and its subdirectories only.</summary>
    public const string TraefikBound = "/etc/traefik";

    /// <summary>Bound of the HAProxy directory (without trailing "/").</summary>
    public const string HaproxyBound = "/etc/haproxy";

    /// <summary>Exit code of the directory check by root (<see cref="DirectoryGuard" />): nothing is changed.</summary>
    public const int DirectoryExit = 48;

    /// <summary>
    ///     Check by root of the directory where the write account will have root write (sudo rules): <c>readlink -f</c> equal to the directory (no link),
    ///     under <paramref name="bound" />, a directory; it and each of its parents owned by root (uid 0), not writable by group or others
    ///     (<c>stat -c '%u %a'</c>); otherwise message and exit <see cref="DirectoryExit" /> before any change. In a directory closed to
    ///     any other account, nobody plants a link on the files root writes. <paramref name="directory" />: an already quoted shell word.
    /// </summary>
    public static string DirectoryGuard(string directory, string bound) => GuardFunction + GuardCall(directory, bound);

    /// <summary><c>wguard</c> shell function of the check (<see cref="DirectoryGuard" />), defined once per command or script: directory, bound.</summary>
    private static string GuardFunction =>
        "wguard() {\n" +
        "  wq=$(readlink -f -- \"$1\" 2>/dev/null)\n" +
        "  case $wq in \"$2\"|\"$2\"/*) ;; *) wq=;; esac\n" +
        "  [ \"$wq\" = \"$1\" ] && [ -d \"$wq\" ] || wq=\n" +
        "  wx=$wq\n" +
        "  while [ -n \"$wx\" ]; do\n" +
        "    wm=$(stat -c \"%u %a\" -- \"$wx\" 2>/dev/null) || { wq=; break; }\n" +
        "    [ \"${wm%% *}\" = 0 ] && [ $((0${wm#* } & 18)) -eq 0 ] || { wq=; break; }\n" +
        "    [ \"$wx\" = / ] && break\n" +
        "    wx=$(dirname -- \"$wx\")\n" +
        "  done\n" +
        $"  [ -n \"$wq\" ] || {{ printf \"%s : %s\\n\" \"$1\" {DoubleQuote(Messages.ProxyAgent_DirectoryUnsafe)} >&2; exit {DirectoryExit}; }}\n}}\n";

    /// <summary>Call of the check, the function already defined in the same command; <paramref name="directory" />: an already quoted shell word.</summary>
    private static string GuardCall(string directory, string bound) => $"wguard {directory} {Quote(bound)}\n";

    private static string DoubleQuote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal) + "\"";

    /// <summary>
    ///     The command to paste is offered for a pre-launch refusal that is due to the agent or the server (not a managed VM, VM
    ///     stopped, agent absent or silent, container); not for Windows (sh command) or for a Traefik configuration without a directory.
    /// </summary>
    public static bool CanPaste(ReverseProxyAgentRefusal refusal) =>
        refusal is ReverseProxyAgentRefusal.NoVm or ReverseProxyAgentRefusal.NotVm or ReverseProxyAgentRefusal.Stopped or ReverseProxyAgentRefusal.AgentSilent;

    /// <summary>
    ///     Script run by the account itself (never root in its directory): ~/.ssh at 700, authorized_keys at 600, the lines of this
    ///     instance removed (same key body, or comment of the instance <see cref="InstanceComment" />: a key deleted then recreated
    ///     does not keep the account), as well as the old lines with only the <see cref="NodeSshRules.KeyComment" /> comment (from before
    ///     the label: another instance that uses it redoes "Connect"), the others kept (keys of another labelled instance
    ///     included), then the current key added once, with the instance comment and limited to the root script of the instance
    ///     (<see cref="GateLines" />: no shell, no port forwarding). Null without a readable key or label.
    /// </summary>
    public static string? KeyScript(string? publicKey, string? tag) =>
        InstanceKeyLine(publicKey, tag) is { } line
            ? KeyHead(KeyBody(publicKey)!, tag!) + $"printf '%s\\n' {Quote($"restrict,command=\"{HelperPath(tag!)} gate\" {line}")} >> ~/.ssh/.authorized_keys.wilco && " +
              "mv -f ~/.ssh/.authorized_keys.wilco ~/.ssh/authorized_keys"
            : null;

    /// <summary>Comment of the wilco key on a proxy, specific to the instance: "wilco-" and its label (<see cref="InstanceTag" />).</summary>
    public static string InstanceComment(string tag) => Constants.Product.Id + "-" + tag;

    /// <summary>The wilco public key with the instance comment (<see cref="InstanceComment" />); null without a readable key or label.</summary>
    public static string? InstanceKeyLine(string? publicKey, string? tag) =>
        KeyBody(publicKey) is { } body && IsTag(tag) ? $"{publicKey!.Trim().Split(' ')[0]} {body} {InstanceComment(tag!)}" : null;

    /// <summary>
    ///     Like <see cref="KeyScript" />, for the read account of a HAProxy: the wilco key set restricted to reading the file
    ///     (<see cref="ReverseProxySites.AuthorizedKey" />: <c>command="cat …",restrict</c>), in place of the old wilco line, the others
    ///     kept. Null without a readable key or safe path.
    /// </summary>
    public static string? ReadKeyScript(string? configPath, string? publicKey, string? tag) =>
        KeyBody(publicKey) is { } body && IsTag(tag) && ReverseProxyValidator.IsHaproxyConfigPath(configPath)
            ? KeyHead(body, tag!) + $"printf '%s\\n' {Quote(ReverseProxySites.AuthorizedKey(configPath!.Trim(), InstanceKeyLine(publicKey, tag)!))} >> ~/.ssh/.authorized_keys.wilco && " +
              "mv -f ~/.ssh/.authorized_keys.wilco ~/.ssh/authorized_keys"
            : null;

    /// <summary>
    ///     Removal of the wilco key from an account (run by the account): the lines of the current key (same body), those with the
    ///     instance comment (old keys of this instance) and the old ones with only <see cref="NodeSshRules.KeyComment" /> taken out of authorized_keys,
    ///     the others kept; nothing to do without the file. Null without a readable key or label.
    /// </summary>
    public static string? DropKeyScript(string? publicKey, string? tag) =>
        KeyBody(publicKey) is { } body && IsTag(tag)
            ? "[ -f ~/.ssh/authorized_keys ] || exit 0; umask 077; " + BodyFilter(body, tag!) + " && mv -f ~/.ssh/.authorized_keys.wilco ~/.ssh/authorized_keys"
            : null;

    /// <summary>Body (base64) of an OpenSSH key on one line with only safe characters; null otherwise.</summary>
    private static string? KeyBody(string? publicKey)
    {
        var line = (publicKey ?? "").Trim();
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || line.Contains('\n', StringComparison.Ordinal) || !parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))
            return null;
        return line.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=' or ' ' or '.' or '_' or '-' or '@' or ':') ? parts[1] : null;
    }

    private static string KeyHead(string body, string tag) =>
        "umask 077; mkdir -p ~/.ssh && chmod 700 ~/.ssh && touch ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && " + Filter(body, tag) + " && ";

    /// <summary>
    ///     Removal: the lines whose key (2nd field after the options if any) is exactly that of wilco, or whose last field is
    ///     the instance comment or the old common comment; a key of another labelled instance is kept.
    /// </summary>
    private static string BodyFilter(string body, string tag) =>
        $"awk -v b={body} -v c={InstanceComment(tag)} -v l={NodeSshRules.KeyComment} '{{ n = split($0, f, /[ \\t]+/); e = $NF; sub(/\\r$/, \"\", e); k = (e == c || e == l); for (i = 1; i < n; i++) {{ v = f[i + 1]; sub(/\\r$/, \"\", v); " +
        "if (f[i] ~ /^(ssh-|ecdsa-|sk-)/ && v == b) k = 1 } } !k' ~/.ssh/authorized_keys > ~/.ssh/.authorized_keys.wilco";

    private static string Filter(string body, string tag) =>
        $"awk -v c={InstanceComment(tag)} -v l={NodeSshRules.KeyComment} -v b={body} '$NF != c && $NF != l && index($0, b) == 0' ~/.ssh/authorized_keys > ~/.ssh/.authorized_keys.wilco";

    /// <summary>
    ///     "Connect" a HAProxy read-only, run as root by the agent (or pasted): the read account and its group created if they
    ///     are missing (shell /bin/sh, without password), kept otherwise; its read-restricted key set by the account itself
    ///     (<see cref="ReadKeyScript" />, <c>su</c>: sudo may be missing); then, if it cannot already read the file, the right to read it (setfacl,
    ///     acl installed if needed). Any failure: code <see cref="ReadExit" />. Null if the account, path or key is not safe.
    /// </summary>
    public static string? ReadCommand(string? user, string? configPath, string? publicKey, string? tag) =>
        ReadSteps(user, configPath, publicKey, tag) is { } steps ? Number([steps])[0] : null;

    private static IReadOnlyList<ScriptStep>? ReadSteps(string? user, string? configPath, string? publicKey, string? tag)
    {
        if (!ReverseProxySiteValidator.IsSshUser(user) || ReadKeyScript(configPath, publicKey, tag) is not { } key)
            return null;
        string login = user!.Trim(), c = configPath!.Trim();
        return
        [
            new ScriptStep(F(Messages.ProxyScript_CheckFile, c), PathGuard(c, ReverseProxyValidator.HaproxyDirectory, ".cfg")),
            new ScriptStep(F(Messages.ProxyScript_Account, login), Account(login, ReadExit)),
            new ScriptStep(F(Messages.ProxyScript_ReadKey, Constants.Product.Id), $"su -s /bin/sh -c {Quote(key)} {login} || exit {ReadExit}"),
            new ScriptStep(Messages.ProxyScript_ReadRight,
                $"su -s /bin/sh -c {Quote($"test -r {c}")} {login} || {{\n" +
                "  command -v setfacl >/dev/null 2>&1 || apt-get install -y acl >/dev/null 2>&1 || dnf install -y acl >/dev/null 2>&1 || apk add acl >/dev/null 2>&1\n" +
                $"  setfacl -m u:{login}:r \"$wp\" || exit {ReadExit}\n}}")
        ];
    }

    /// <summary>Exit code of the file check by root: once links are followed, not an ordinary file of the expected directory (nothing is changed).</summary>
    public const int PathExit = 47;

    /// <summary>
    ///     First step of a root command that gives a right on a file (<see cref="ReadCommand" />): the path resolved by
    ///     <c>readlink -f</c> (links followed, variable <c>wp</c>) must stay under <paramref name="directory" />, end with
    ///     <paramref name="extension" /> and be an ordinary file; otherwise message and exit <see cref="PathExit" /> before any change
    ///     (a link /etc/haproxy/x.cfg to /etc/shadow gets neither right nor key). Path already validated by the caller (safe characters).
    /// </summary>
    public static string PathGuard(string path, string directory, string extension) =>
        $"wp=$(readlink -f -- {Quote(path)} 2>/dev/null)\n" +
        $"case \"$wp\" in {Quote(directory)}*{Quote(extension)}) ;; *) wp=;; esac\n" +
        $"[ -n \"$wp\" ] && [ -f \"$wp\" ] || {{ echo {Quote(F(Messages.ProxyAgent_PathResolved, path, directory))} >&2; exit {PathExit}; }}\n";

    /// <summary>
    ///     "Read and write" of a HAProxy: <see cref="ReadCommand" /> then <see cref="HaproxyCommand" /> (write account), shown and
    ///     pasted as a single command; null if either is missing. The agent runs them one after the other (<see cref="ReadWriteParts" />:
    ///     each under the length of a command in a VM), the second only if the first succeeded.
    /// </summary>
    public static string? ReadWriteCommand(string? readUser, string? configPath, string? writeUser, string? publicKey, string? tag, int maxKiB = DefaultWriteMaxKiB) =>
        ReadWriteParts(readUser, configPath, writeUser, publicKey, tag, maxKiB) is { } parts ? JoinParts(parts) : null;

    /// <summary>The two commands of <see cref="ReadWriteCommand" />, in order; null if either is missing.</summary>
    public static IReadOnlyList<string>? ReadWriteParts(string? readUser, string? configPath, string? writeUser, string? publicKey, string? tag,
        int maxKiB = DefaultWriteMaxKiB) =>
        ReadSteps(readUser, configPath, publicKey, tag) is { } read && HaproxySteps(writeUser, publicKey, configPath, tag, maxKiB) is { Count: > 1 } write
            ? Number([read, .. write]) : null;

    /// <summary>Copy set aside of the sudo file by the removal of an old version; "." in the name: sudo never reads it. Erased on removal.</summary>
    public static string SudoersAside(string tag) => $"/etc/sudoers.d/.{Constants.Product.Id}-proxy-{tag}.old";

    /// <summary>
    ///     "Remove write access" (run as root): the sudo file of this instance (<see cref="SudoersFile" />, and its copy
    ///     <see cref="SudoersAside" /> from an old version) and its root script erased, without <c>visudo -c</c> of the whole configuration: removing
    ///     a single-rule file breaks no syntax, and another file in 0644 (which sudo accepts) caused the removal to be refused; the wilco key
    ///     removed from the write account by the account itself (<see cref="DropKeyScript" />, the other keys
    ///     kept). The file of another instance and the old common file (<see cref="LegacySudoersFile" />) are not touched. The account
    ///     is kept. Null without a safe account, key or label.
    /// </summary>
    public static string? RemoveWriteCommand(string? user, string? publicKey, string? tag)
    {
        if (!ReverseProxySiteValidator.IsSshUser(user) || DropKeyScript(publicKey, tag) is not { } drop)
            return null;
        var login = user!.Trim();
        string file = SudoersFile(tag!), aside = SudoersAside(tag!);
        return Number(
        [
            [
                new ScriptStep(F(Messages.ProxyScript_RemoveRule, HelperPath(tag!)), $"rm -f -- {file} {aside} {HelperPath(tag!)} || exit 1"),
                new ScriptStep(F(Messages.ProxyScript_RemoveKey, Constants.Product.Id, login), $"id -u {login} >/dev/null 2>&1 || exit 0\nsu -s /bin/sh -c {Quote(drop)} {login} || exit 1")
            ]
        ])[0];
    }

    /// <summary>End of the pasted script (<see cref="Manual" />): never a line of a wilco script.</summary>
    public const string PasteEnd = "WILCO_FIN";

    /// <summary>
    ///     The agent script to paste into a root shell, copied as is between a header line and its end (quoted "here" document:
    ///     neither "$", "!" nor a quote is interpreted in it by the shell that pastes); run by a separate <c>sh</c>, an "exit" does not close
    ///     the administrator's shell, then "OK" or "KO (code)". Null like the command, or if one of its lines is the end.
    /// </summary>
    public static string? Manual(string? command) =>
        command is null || command.Split('\n').Contains(PasteEnd, StringComparer.Ordinal) ? null
            : $"sh -c \"$(cat <<'{PasteEnd}'\n{command}\n{PasteEnd}\n)\" && echo OK || echo \"KO ($?)\"";

    /// <summary>Refusal before any launch: the proxy server linked to a VM, then the same refusals as the Docker connection.</summary>
    public static ReverseProxyAgentRefusal Before(bool vmFound, GuestType type, bool template, bool running, bool agentAnswers, bool windows) =>
        !vmFound ? ReverseProxyAgentRefusal.NoVm
        : DockerAgentRules.Before(type, template, running, agentAnswers, windows) switch
        {
            DockerAgentRefusal.NotVm => ReverseProxyAgentRefusal.NotVm,
            DockerAgentRefusal.Stopped => ReverseProxyAgentRefusal.Stopped,
            DockerAgentRefusal.AgentSilent => ReverseProxyAgentRefusal.AgentSilent,
            DockerAgentRefusal.Windows => ReverseProxyAgentRefusal.Windows,
            _ => ReverseProxyAgentRefusal.None
        };

    /// <summary>Outcome according to the exit code of the command.</summary>
    public static ReverseProxyAgentRefusal After(int? exitCode) => exitCode switch
    {
        0 => ReverseProxyAgentRefusal.None,
        NoAccountExit => ReverseProxyAgentRefusal.NoAccount,
        NoSudoExit => ReverseProxyAgentRefusal.NoSudo,
        SudoRejectedExit => ReverseProxyAgentRefusal.SudoRejected,
        ReadExit => ReverseProxyAgentRefusal.ReadFailed,
        PathExit => ReverseProxyAgentRefusal.PathRefused,
        DirectoryExit => ReverseProxyAgentRefusal.DirectoryUnsafe,
        _ => ReverseProxyAgentRefusal.Failed
    };

    /// <summary>Readable reason of a refusal; null for <see cref="ReverseProxyAgentRefusal.None" />.</summary>
    public static string? Reason(ReverseProxyAgentRefusal refusal, string proxyName, string vmName, string user, string? path = null, int? exitCode = null) =>
        refusal switch
        {
            ReverseProxyAgentRefusal.None => null,
            ReverseProxyAgentRefusal.NoVm => F(Messages.ProxyAgent_NoVm, proxyName),
            ReverseProxyAgentRefusal.NotVm => Messages.ProxyAgent_NotVm,
            ReverseProxyAgentRefusal.Stopped => F(Messages.ProxyAgent_Stopped, vmName),
            ReverseProxyAgentRefusal.AgentSilent => F(Messages.ProxyAgent_AgentSilent, vmName),
            ReverseProxyAgentRefusal.Windows => F(Messages.ProxyAgent_Windows, vmName),
            ReverseProxyAgentRefusal.NoDirectory => F(Messages.ProxyAgent_NoDirectory, vmName, path ?? ""),
            ReverseProxyAgentRefusal.NoAccount => F(Messages.ProxyAgent_NoAccount, vmName, user.Trim()),
            ReverseProxyAgentRefusal.NoSudo => F(Messages.ProxyAgent_NoSudo, vmName),
            ReverseProxyAgentRefusal.SudoRejected => F(Messages.ProxyAgent_SudoRejected, vmName, user.Trim()),
            ReverseProxyAgentRefusal.ReadFailed => F(Messages.ProxyAgent_ReadFailed, vmName, user.Trim(), path ?? ""),
            ReverseProxyAgentRefusal.PathRefused => F(Messages.ProxyAgent_PathResolved, path ?? "", ReverseProxyValidator.HaproxyDirectory),
            ReverseProxyAgentRefusal.DirectoryUnsafe => F(Messages.ProxyAgent_DirectoryUnsafeOn, vmName),
            _ => F(Messages.ProxyAgent_Failed, vmName, exitCode ?? -1)
        };

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
