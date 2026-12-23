using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "guest-run" command of the SSH key, simulated for deploying the Docker key and the write account of a reverse proxy through the guest agent:
///     silent agent or blocked guest-exec like the real script (launch refused, code 125); Docker present on the VMs no. % 5 = 4 (those that
///     listen through docker-proxy), otherwise code 41 of the check; output followed by the script markers (wilco-launched, -bytes, -exit).
///     Any other free command keeps the previous behaviour (null: refused further on).
/// </summary>
public sealed partial class FakePveState
{
    internal FakeShellAnswer? GuestRunSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("guest-run ", StringComparison.Ordinal) || Shell(node).Version < 39)
            return null;
        var match = GuestRunRegex().Match(command[10..]);
        if (!match.Success)
            return null;
        string script;
        try
        {
            script = Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups["b64"].Value));
        }
        catch (FormatException)
        {
            return null;
        }

        // Account of a reverse proxy: write (sudo rules), read (key limited to cat) or removal of the write access.
        // Connection of a Docker host (read and write: docker group; read-only: read script): played as Docker, not as a proxy.
        var docker = script.Contains("usermod -aG docker", StringComparison.Ordinal) || script.Contains("/docker-read-", StringComparison.Ordinal)
                     || script.Contains("command -v docker ", StringComparison.Ordinal);
        var proxyAccount = !docker && (script.Contains("/etc/sudoers.d/", StringComparison.Ordinal) || script.Contains(",restrict ", StringComparison.Ordinal)
                                       || script.Contains("/usr/local/lib/wilco/", StringComparison.Ordinal));
        if (match.Groups["place"].Value == "vm" && script.Contains("/tmp/wilco-app-", StringComparison.Ordinal))
        {
            // Step of an application template: kept as is, successful unless it contains the failure text of the VM.
            var appVm = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
            if (GuestProblem(node, appVm) is { } muted)
                return Marked(0, [.. muted.Output], launched: false, exit: muted.Exit);
            AppScripts.Enqueue((appVm, script));
            if (AppSshFailOn.TryGetValue(appVm, out var cut) && script.Contains(cut, StringComparison.Ordinal))
                return new FakeShellAnswer(255, []) { Errors = ["Connection closed by remote host"] };
            return AppFailOn.TryGetValue(appVm, out var fail) && script.Contains(fail, StringComparison.Ordinal)
                ? Marked(0, ["install failed"], launched: true, exit: 2)
                : Marked(0, ["ok"], launched: true, exit: 0);
        }

        if (match.Groups["place"].Value == "vm" && script.Contains("/proc/sys/vm/drop_caches", StringComparison.Ordinal))
            return DropCaches(node, int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture));

        if (match.Groups["place"].Value != "vm" || !(proxyAccount || docker))
            return null;
        var vmId = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
        if (GuestProblem(node, vmId) is { Exit: 125 })
            return Marked(0, [$"maint: QEMU guest agent of VM {vmId} not answering"], launched: false, exit: 125);
        if (GuestProblem(node, vmId) is { } absent)
            return Marked(0, [.. absent.Output], launched: false, exit: absent.Exit);
        if (proxyAccount)
        {
            // Account of a reverse proxy: sudo present except on the VMs of NoSudoVms (code 43 of the check).
            ProxyAccountScripts[vmId] = script;
            ProxyAccountRuns.Enqueue((vmId, script));
            return Marked(0, [], launched: true, exit: NoSudoVms.ContainsKey(vmId) ? 43 : 0);
        }

        return vmId % 5 == 4 ? Marked(0, [], launched: true, exit: 0) : Marked(0, [], launched: true, exit: 41);

        static FakeShellAnswer Marked(int sshExit, IReadOnlyList<string> output, bool launched, int exit)
        {
            var bytes = output.Sum(line => Encoding.UTF8.GetByteCount(line) + 1);
            return new FakeShellAnswer(sshExit, [.. output, $"wilco-launched={(launched ? 1 : 0)}", $"wilco-bytes={bytes}", $"wilco-exit={exit}"]);
        }
    }

    /// <summary>Dropping the cache of a VM (Free the RAM): success, then the guest's "/proc/meminfo" (total, available = unused RAM).</summary>
    private FakeShellAnswer DropCaches(string node, int vmId)
    {
        if (GuestProblem(node, vmId) is { } problem)
            return new FakeShellAnswer(0, [.. problem.Output, "wilco-launched=0", "wilco-bytes=0", $"wilco-exit={problem.Exit}"]);
        FakeGuest guest;
        lock (_Lock)
            guest = _Guests.First(g => g.VmId == vmId && g.Node == node);
        string[] meminfo = [$"MemTotal: {guest.MaxMem / 1024} kB", $"MemAvailable: {(guest.MaxMem - guest.Mem) / 1024} kB"];
        var bytes = meminfo.Sum(line => Encoding.UTF8.GetByteCount(line) + 1);
        return new FakeShellAnswer(0, [.. meminfo, "wilco-launched=1", $"wilco-bytes={bytes}", "wilco-exit=0"]);
    }

    /// <summary>Application template steps received (VM, script), in order (tests).</summary>
    public ConcurrentQueue<(int VmId, string Script)> AppScripts { get; } = new();

    /// <summary>Text that makes a step of an application template fail on a VM (code 2), for the tests.</summary>
    public ConcurrentDictionary<int, string> AppFailOn { get; } = new();

    /// <summary>Text that cuts the SSH session during a step of an application template on a VM (code 255), for the tests.</summary>
    public ConcurrentDictionary<int, string> AppSshFailOn { get; } = new();

    /// <summary>Last command of a reverse proxy account (read, write, removal) received per VM (tests: what was launched).</summary>
    public ConcurrentDictionary<int, string> ProxyAccountScripts { get; } = new();

    /// <summary>All the account commands of a reverse proxy launched, in order (a command in several stages: one launch per stage).</summary>
    public ConcurrentQueue<(int VmId, string Script)> ProxyAccountRuns { get; } = new();

    /// <summary>VMs without sudo for the write account command (tests: "sudo missing" refusal).</summary>
    public ConcurrentDictionary<int, bool> NoSudoVms { get; } = new();

    /// <summary>File read next by GET …/agent/file-read in the VM (tests: static Traefik configuration).</summary>
    public void PutAgentFile(int vmId, string file, string content)
    {
        lock (_Lock)
            _AgentFiles[$"{vmId}|{file}"] = Encoding.UTF8.GetBytes(content);
    }

    [GeneratedRegex("^(?<place>vm|ct)(?<vm>[1-9][0-9]{2,8}):[0-9]+:[0-9]+:(?<b64>[A-Za-z0-9+/=]+)$")]
    private static partial Regex GuestRunRegex();
}
