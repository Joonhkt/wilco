using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Command suggested by the AI, pure core: where it runs (<see cref="Where" />), whether it can be typed into a terminal
///     without being run (<see cref="CanType" />: no control character, so never an Enter), and whether it is a read that "Run"
///     accepts (<see cref="ReadOnlyTokens" />: strict allowlist, every word checked, no shell operator). The node script
///     ("run-readonly", <see cref="NodeSshRules.AiReadOnlyCommands" />) repeats exactly the same checks before running anything.
/// </summary>
public static partial class AiCommandRules
{
    /// <summary>Longest command accepted (characters), same as a solution command.</summary>
    public const int MaxLength = AiFixRules.MaxCommand;

    /// <summary>Most output kept and shown (characters): the beginning, or the end for dmesg.</summary>
    public const int MaxOutput = 65_536;

    /// <summary>Most log lines requested (journalctl -n).</summary>
    public const int MaxJournalLines = 500;

    /// <summary>Output carried over into the next "It doesn't work" (characters, the end).</summary>
    public const int PromptOutput = 4_000;

    /// <summary>Line added by the script after the output: the exit code of the command.</summary>
    public const string ExitLine = "wilco-exit=";

    /// <summary>Proxmox node tools: a command that starts with one of them runs on the node, not in the VM.</summary>
    private static readonly HashSet<string> _HostTools = new(StringComparer.Ordinal)
    {
        "qm", "pct", "pvesh", "pvecm", "pveversion", "pvesm", "pveceph", "pvenode", "pvesr", "pveperf", "pvereport", "pveam", "pvesubscription",
        "pve-firewall", "ha-manager", "vzdump", "qmrestore", "ceph", "rados", "rbd", "zpool", "zfs", "corosync-cfgtool", "corosync-quorumtool",
        "proxmox-boot-tool"
    };

    /// <summary>Proxmox services: "systemctl status pveproxy", "journalctl -u ceph-osd@2" are about the node.</summary>
    private static readonly string[] _HostServices = ["pve", "ceph", "corosync", "proxmox", "spiceproxy", "qmeventd", "lxcfs", "watchdog-mux"];

    /// <summary>Tools readable on the node only (never in a VM).</summary>
    private static readonly HashSet<string> _HostOnly = new(StringComparer.Ordinal) { "ceph", "qm", "pct", "pvecm", "zpool" };

    private static readonly string[] _LsOptions = ["-l", "-a", "-la", "-al", "-lh", "-hl", "-lah", "-alh", "-lha", "-1", "-d", "-ld"];
    private static readonly string[] _DfOptions = ["-h", "-hT", "-Th", "-T", "-i", "-ih", "-hi"];
    private static readonly string[] _DuOptions = ["-sh", "-hs", "-s"];
    private static readonly string[] _FreeOptions = ["-h", "-m", "-g", "-k", "-b"];
    private static readonly string[] _IpObjects = ["a", "addr", "route"];
    private static readonly string[] _SsOptions = ["-tlnp", "-tulnp", "-tulpn", "-ltnp", "-lntp", "-tlpn"];
    private static readonly string[] _Priorities = ["0", "1", "2", "3", "4", "5", "6", "7", "emerg", "alert", "crit", "err", "warning", "notice", "info", "debug"];
    /// <summary>
    ///     Files that cat may read (allowlist): logs, kernel state and configuration files known to hold no secret.
    ///     "*" stands for any characters, "/" included (like a shell "case" pattern: the script keeps the same list).
    ///     Everything else is refused, even under /etc: guest files (cloud-init), IPAM, subscription, fstab, iSCSI…
    /// </summary>
    public static readonly IReadOnlyList<string> CatReadable =
    [
        "/var/log/*",
        "/proc/cpuinfo", "/proc/meminfo", "/proc/loadavg", "/proc/uptime", "/proc/version", "/proc/mounts", "/proc/diskstats", "/proc/partitions",
        "/proc/mdstat", "/proc/swaps", "/proc/vmstat", "/proc/stat", "/proc/filesystems", "/proc/interrupts", "/proc/modules", "/proc/cmdline",
        "/proc/pressure/*", "/proc/net/dev", "/proc/net/route", "/proc/net/snmp", "/proc/net/bonding/*", "/proc/sys/*", "/proc/spl/kstat/zfs/*",
        "/etc/hostname", "/etc/hosts", "/etc/os-release", "/etc/debian_version", "/etc/lsb-release", "/etc/redhat-release", "/etc/issue",
        "/etc/timezone", "/etc/resolv.conf", "/etc/nsswitch.conf", "/etc/group", "/etc/network/interfaces",
        "/etc/network/interfaces.d/*", "/etc/sysconfig/network-scripts/ifcfg-*", "/etc/apt/sources.list", "/etc/apt/sources.list.d/*",
        "/etc/sysctl.conf", "/etc/sysctl.d/*", "/etc/modprobe.d/*", "/etc/modules", "/etc/default/grub", "/etc/kernel/cmdline",
        "/etc/systemd/journald.conf", "/etc/systemd/timesyncd.conf", "/etc/chrony/chrony.conf", "/etc/chrony.conf", "/etc/ntp.conf",
        "/etc/security/limits.conf", "/etc/docker/daemon.json", "/etc/ceph/ceph.conf", "/etc/corosync/corosync.conf",
        "/etc/pve/storage.cfg", "/etc/pve/datacenter.cfg", "/etc/pve/corosync.conf", "/etc/pve/ceph.conf", "/etc/pve/replication.cfg",
        "/etc/pve/jobs.cfg", "/etc/pve/vzdump.cron", "/etc/pve/.version", "/etc/pve/.members", "/etc/pve/ha/*", "/etc/pve/firewall/*",
        "/etc/pve/nodes/*/host.fw", "/etc/pve/sdn/zones.cfg", "/etc/pve/sdn/vnets.cfg", "/etc/pve/sdn/subnets.cfg"
    ];

    /// <summary>Files never read by "cat", even under /etc or /proc (words searched in lowercase): passwords, keys, secrets.</summary>
    private static readonly string[] _SecretWords =
        ["shadow", "sudoers", "/priv/", "/ssh/", "/.ssh", "key", "secret", "token", "passw", "credential", "environ", "kcore", "kmsg", "-maint", "psk", "wireguard", "wpa_supplicant",
         "system-connections", "openvpn", "/private", "debian.cnf"];

    private static readonly string[] _SecretEnds = [".pem", ".p12", ".pfx", "/mem"];

    /// <summary>
    ///     Where the command runs: on the node for a Proxmox tool (qm, pct, pvesh, ceph, zpool…); otherwise in the targeted VM or
    ///     container if there is one (even for "systemctl status pveproxy": the chosen target is respected); on the node if the target is
    ///     a node; also on the node for the unit of a Proxmox service without a target; unknown otherwise.
    /// </summary>
    public static AiCommandWhere Where(string? command, bool hasGuest, bool hasNode)
    {
        var tokens = Tokens(command);
        if (tokens.Count == 0)
            return AiCommandWhere.Unknown;
        var tool = tokens[0] == "sudo" && tokens.Count > 1 ? tokens[1] : tokens[0];
        if (_HostTools.Contains(tool))
            return AiCommandWhere.Host;
        if (hasGuest)
            return AiCommandWhere.Guest;
        if (hasNode)
            return AiCommandWhere.Host;
        return tool is "systemctl" or "journalctl" or "service" && tokens.Any(IsHostService) ? AiCommandWhere.Host : AiCommandWhere.Unknown;
    }

    /// <summary>
    ///     The command can be typed into a terminal without being run: not empty, at most <see cref="MaxLength" /> characters, and no
    ///     control character (\r, \n, escape, tab, nothing below 0x20 nor from 0x7f to 0x9f): never an Enter sent on the person's behalf.
    /// </summary>
    public static bool CanType(string? command) =>
        !string.IsNullOrWhiteSpace(command) && command.Length <= MaxLength && !command.Any(c => c < 0x20 || c is >= (char)0x7f and <= (char)0x9f);

    /// <summary>"Run" possible: a read from the allowlist, in this place.</summary>
    public static bool IsReadOnly(string? command, AiCommandWhere where) => ReadOnlyTokens(command, where) is not null;

    /// <summary>
    ///     Words of a read command from the allowlist, null otherwise. Strict allowlist: cat (file under /etc, /var/log or /proc, except
    ///     secrets), ls, df, du -s, free, uptime, ip a|addr|route, ss -tlnp, systemctl status &lt;unit&gt;, journalctl --no-pager -n &lt;N ≤ 500&gt;
    ///     (plus -u, -b, -k, -p), lsblk, dmesg; on the node only: ceph -s|status|health [detail], ceph osd tree, qm and pct
    ///     config|status &lt;number&gt; or list, pvecm status, zpool status [pool]. Each word has only letters, digits and ". _ / @ : = + - ":
    ///     no shell operator (; &amp; | &gt; &lt; ` $( ' " * ~), no option or argument outside the list.
    /// </summary>
    public static IReadOnlyList<string>? ReadOnlyTokens(string? command, AiCommandWhere where)
    {
        if (where == AiCommandWhere.Unknown || !CanType(command))
            return null;
        var tokens = Tokens(command);
        if (tokens.Count == 0 || !tokens.All(t => Word().IsMatch(t)))
            return null;
        var tool = tokens[0];
        var args = tokens.Skip(1).ToList();
        if (_HostOnly.Contains(tool) && where != AiCommandWhere.Host)
            return null;
        var allowed = tool switch
        {
            "cat" => args is [var file] && CatPath(file),
            "ls" => Ls(args),
            "df" => args is [] || (args is [var o] && _DfOptions.Contains(o)),
            "du" => args is [var o, var path] && _DuOptions.Contains(o) && Path(path),
            "free" => args is [] || (args is [var o] && _FreeOptions.Contains(o)),
            "uptime" => args is [] or ["-p"],
            "ip" => args is [var o] && _IpObjects.Contains(o),
            "ss" => args is [var o] && _SsOptions.Contains(o),
            "lsblk" => args is [] or ["-f"],
            "dmesg" => args is [] or ["-T"],
            "systemctl" => SystemctlStatus(args),
            "journalctl" => Journal(args),
            "ceph" => args is ["-s"] or ["status"] or ["health"] or ["health", "detail"] or ["osd", "tree"],
            "qm" or "pct" => args is ["list"] || (args is [var verb, var id] && verb is "config" or "status" && VmId().IsMatch(id)),
            "pvecm" => args is ["status"],
            "zpool" => args is ["status"] || (args is ["status", var pool] && Pool().IsMatch(pool)),
            _ => false
        };
        return allowed ? tokens : null;
    }

    /// <summary>Output kept in full except for dmesg, where the end is kept (the most recent).</summary>
    public static bool KeepsEnd(IReadOnlyList<string> tokens) => tokens is ["dmesg", ..];

    /// <summary>
    ///     Argument of "run-readonly" (a single word for the script): the place ("host", "ct101" container, "vm101" VM through the QEMU agent)
    ///     then the words of the command, separated by commas (no word contains one).
    /// </summary>
    public static string Argument(AiCommandWhere where, GuestType type, int vmId, IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var place = where == AiCommandWhere.Host ? "host" : string.Create(CultureInfo.InvariantCulture, $"{(type == GuestType.Lxc ? "ct" : "vm")}{vmId}");
        return string.Join(',', [place, .. tokens]);
    }

    /// <summary>
    ///     Script output once read: the final line "wilco-exit=N" removed (the exit code), the rest cut to <see cref="MaxOutput" />
    ///     characters (the end for dmesg).
    /// </summary>
    public static (string Output, int? ExitCode, bool Truncated) ReadOutput(string? raw, bool keepEnd)
    {
        var text = (raw ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        int? exit = null;
        var last = text.LastIndexOf('\n') + 1;
        if (text[last..].StartsWith(ExitLine, StringComparison.Ordinal))
        {
            if (int.TryParse(text[(last + ExitLine.Length)..], NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                exit = code;
            text = text[..last].TrimEnd('\n');
        }

        if (text.Length <= MaxOutput)
            return (text, exit, false);
        return (keepEnd ? text[^MaxOutput..] : text[..MaxOutput], exit, true);
    }

    /// <summary>Excerpt of a command that was run, for the next "It doesn't work": the command, its code, the end of its output.</summary>
    public static string PromptBlock(AiCommandRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var output = run.Output.Length <= PromptOutput ? run.Output : run.Output[^PromptOutput..];
        return string.Create(CultureInfo.InvariantCulture, $"$ {run.Command}\n{output.TrimEnd()}\n{ExitLine}{(run.ExitCode is { } c ? c.ToString(CultureInfo.InvariantCulture) : "?")}");
    }

    private static List<string> Tokens(string? command) =>
        string.IsNullOrWhiteSpace(command) ? [] : [.. command.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static bool IsHostService(string token)
    {
        var unit = token.StartsWith("--unit=", StringComparison.Ordinal) ? token[7..] : token;
        return _HostServices.Any(p => unit.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Absolute path, 200 characters at most, without "." or ".." or an empty segment ("/proc//1" bypassed the refusal of processes).</summary>
    private static bool Path(string path) =>
        path.StartsWith('/') && path.Length <= 200 && PathChars().IsMatch(path) && !path.Contains("//", StringComparison.Ordinal)
        && !path.Split('/').Any(s => s is "." or "..");

    /// <summary>File read by cat: on the <see cref="CatReadable" /> list, and never the name of a secrets file (second barrier).</summary>
    private static bool CatPath(string path)
    {
        if (!Path(path) || !CatReadable.Any(p => Glob(path, p)))
            return false;
        var low = path.ToLowerInvariant();
        return !_SecretWords.Any(w => low.Contains(w, StringComparison.Ordinal)) && !_SecretEnds.Any(e => low.EndsWith(e, StringComparison.Ordinal));
    }

    /// <summary>Shell "case" pattern reduced to "*" (any characters, "/" included).</summary>
    private static bool Glob(string text, string pattern)
    {
        var star = pattern.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
            return text == pattern;
        var head = pattern[..star];
        var tail = pattern[(star + 1)..];
        if (!text.StartsWith(head, StringComparison.Ordinal))
            return false;
        for (var i = head.Length; i <= text.Length; i++)
            if (Glob(text[i..], tail))
                return true;
        return false;
    }

    /// <summary>ls: one option from the list and one path, each at most once.</summary>
    private static bool Ls(List<string> args)
    {
        if (args.Count > 2)
            return false;
        var options = args.Count(a => _LsOptions.Contains(a));
        var paths = args.Where(a => !_LsOptions.Contains(a)).ToList();
        return options <= 1 && paths.Count <= 1 && paths.All(Path);
    }

    /// <summary>systemctl status &lt;unit&gt; [--no-pager]: a single unit.</summary>
    private static bool SystemctlStatus(List<string> args)
    {
        if (args is not ["status", .. var rest] || rest.Count is < 1 or > 2)
            return false;
        var pagers = rest.Count(a => a == "--no-pager");
        var units = rest.Where(a => a != "--no-pager").ToList();
        return pagers <= 1 && units.Count == 1 && Unit().IsMatch(units[0]);
    }

    /// <summary>journalctl: --no-pager and -n &lt;1 to 500&gt; required; -u &lt;unit&gt;, -b, -k, -p &lt;priority&gt; allowed, each once.</summary>
    private static bool Journal(List<string> args)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var flag = args[i];
            if (!seen.Add(flag))
                return false;
            switch (flag)
            {
                case "--no-pager" or "-b" or "-k":
                    break;
                case "-n" when i + 1 < args.Count && Lines().IsMatch(args[i + 1])
                               && int.Parse(args[i + 1], CultureInfo.InvariantCulture) <= MaxJournalLines:
                case "-u" when i + 1 < args.Count && Unit().IsMatch(args[i + 1]):
                case "-p" when i + 1 < args.Count && _Priorities.Contains(args[i + 1]):
                    i++;
                    break;
                default:
                    return false;
            }
        }

        return seen.Contains("--no-pager") && seen.Contains("-n");
    }

    [GeneratedRegex(@"^[A-Za-z0-9._/@:=+-]+\z")]
    private static partial Regex Word();

    [GeneratedRegex(@"^/[A-Za-z0-9._/@:+-]*\z")]
    private static partial Regex PathChars();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9@._:-]{0,99}\z")]
    private static partial Regex Unit();

    [GeneratedRegex(@"^[1-9][0-9]{0,8}\z")]
    private static partial Regex VmId();

    [GeneratedRegex(@"^[1-9][0-9]{0,2}\z")]
    private static partial Regex Lines();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}\z")]
    private static partial Regex Pool();
}
