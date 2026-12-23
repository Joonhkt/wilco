using System.Globalization;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     Services of the VMs: "listen n°,n°…" of the simulated SSH key, in the format of the real script (one "guest=" … "guest-end=" block per
///     VM, raw ss output for a container, qm guest exec JSON for a VM). Each VM gets believable services, always the
///     same ones, derived from its number; a VM without an agent, or one Linux VM in nine (execution blocked, as on Red Hat), answers with the
///     Proxmox error.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly JsonSerializerOptions _Pretty = new() { WriteIndented = true, IndentSize = 3 };

    internal FakeShellAnswer Listen(string node, string argument)
    {
        if (argument.Length == 0 || !argument.All(c => c is >= '0' and <= '9' or ',') || argument.Split(',').Any(p => p.Length == 0 || p[0] == '0'))
            return new FakeShellAnswer(2, [$"commande refusée : listen {argument}"]);
        var output = new List<string>();
        // Additional software read (FakeSoftware).
        var software = Shell(node).Version >= 21;
        foreach (var vmId in argument.Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)))
        {
            output.Add($"guest={vmId}");
            FakeGuest? guest;
            List<string> probe = [];
            string[] windowsConnections = [];
            lock (_Lock)
            {
                guest = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node);
                if (guest is not null)
                {
                    probe = IsLinksDemo(guest) ? LinksDemoProbe(guest) : ProbeLines(guest);
                    windowsConnections = [.. WindowsConnections(guest)];
                    if (software && !IsWindows(guest))
                        probe.AddRange(SoftwareLines(guest));
                }
            }

            if (guest is null)
                output.Add("type=absent");
            else if (guest.Type == "lxc")
            {
                output.Add("type=lxc");
                output.AddRange(Ss(vmId));
                output.AddRange(probe);
            }
            else if (guest.Status != "running" || !AgentOn(guest))
            {
                output.AddRange(["type=linux", "QEMU guest agent is not running", "exit=255"]);
            }
            else if ((guest.Config.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal))
            {
                output.Add("type=windows");
                output.AddRange(Exec(string.Join("\r\n", Netstat(vmId).Concat(windowsConnections))));
                output.AddRange(Exec(string.Join("\r\n", Tasklist(vmId))));
                if (software)
                    output.AddRange(Exec(FakeSoftware.WindowsOutput(vmId)));
            }
            else if (ExecBlocked(guest))
                output.AddRange(["type=linux", "Agent error: Command guest-exec has been disabled: the command is not allowed", "exit=255"]);
            else
            {
                output.Add("type=linux");
                output.AddRange(Exec(string.Join('\n', (IsLinksDemo(guest) ? LinksDemoSs(guest) : Ss(vmId, guest.Fresh)).Concat(probe)) + "\n"));
            }

            output.Add($"guest-end={vmId}");
        }

        return new FakeShellAnswer(0, output);
    }

    /// <summary>
    ///     GET .../agent/get-osinfo: <c>{ data: { result: { id, name, pretty-name, version-id, kernel-release, kernel-version, machine } } }</c>; 500 error if the VM is stopped or without
    ///     an agent, like Proxmox. Windows for a "win…" OS type, otherwise a Linux derived from the VM number.
    /// </summary>
    internal Dictionary<string, object?> AgentOsInfo(FakeGuest g)
    {
        lock (_Lock)
        {
            // Token without VM.GuestAgent.Audit (PVE 9; VM.Monitor in PVE 8): read refused, like Proxmox, even with the agent running.
            if (Options.DeniedPrivileges.Contains("VM.GuestAgent.Audit", StringComparer.Ordinal))
                throw new FakePveException(403, $"Permission check failed (/vms/{g.VmId.ToString(CultureInfo.InvariantCulture)}, VM.GuestAgent.Audit)");
            if (g.Status != "running" || !AgentOn(g) || AgentSilent(g))
                throw new FakePveException(500, "QEMU guest agent is not running");
            var (id, name, pretty, version) = (g.Config.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal)
                ? ("mswindows", "Microsoft Windows", FakeSoftware.WindowsOs(g.VmId).Pretty, FakeSoftware.WindowsOs(g.VmId).Version)
                : LinuxOs(g);
            var windows = id == "mswindows";
            var (release, kernelVersion) = windows ? ("20348", "10.0") : (FakeSoftware.LinuxKernel(id, version), "#1 SMP PREEMPT_DYNAMIC");
            return new Dictionary<string, object?>
            {
                ["result"] = new Dictionary<string, object?>
                {
                    ["id"] = id, ["name"] = name, ["pretty-name"] = pretty, ["version-id"] = version,
                    ["kernel-release"] = release, ["kernel-version"] = kernelVersion, ["machine"] = "x86_64"
                }
            };
        }
    }

    /// <summary>Software of a Linux VM or a container, according to its services (called under the lock); none on a new VM.</summary>
    private static IEnumerable<string> SoftwareLines(FakeGuest g)
    {
        var vmId = g.VmId;
        var used = !g.Fresh;
        return FakeSoftware.LinuxLines(vmId, g.Type == "lxc", nginx: used && vmId % 3 == 0, postgres: used && vmId % 5 == 2, java: used && vmId % 7 == 3,
            redis: used && (vmId % 6 == 5 || vmId % 8 == 1), g.LinuxSystem);
    }

    /// <summary>qm guest exec response: indented JSON (brace alone at the start and at the end), like Proxmox.</summary>
    private static string[] Exec(string text) =>
        JsonSerializer.Serialize(new Dictionary<string, object> { ["exitcode"] = 0, ["exited"] = 1, ["out-data"] = text }, _Pretty).Split('\n');

    /// <summary>Ports of a Linux VM (ss -tlnpH): SSH almost everywhere, nginx, PostgreSQL, Tomcat, Redis depending on the number; SSH only on a new VM.</summary>
    private static IEnumerable<string> Ss(int vmId, bool fresh = false)
    {
        string Line(string local, string program, int pid) => $"LISTEN 0      511          {local,-20} 0.0.0.0:*    users:((\"{program}\",pid={pid},fd=6))";
        yield return Line("127.0.0.53%lo:53", "systemd-resolve", 512);
        if (fresh || vmId % 4 != 1)
            yield return Line("0.0.0.0:22", "sshd", 801);
        if (fresh)
            yield break;
        if (vmId % 3 == 0)
        {
            yield return Line("0.0.0.0:80", "nginx", 1204);
            yield return Line("0.0.0.0:443", "nginx", 1204);
        }

        if (vmId % 5 == 2)
            yield return Line("0.0.0.0:5432", "postgres", 990);
        if (vmId % 7 == 3)
            yield return Line("*:8080", "java", 1502);
        if (vmId % 6 == 5)
            yield return Line("127.0.0.1:6379", "redis-server", 640);
        if (vmId % 8 == 1)
            yield return Line("0.0.0.0:6379", "redis-server", 641);
        if (vmId % 5 == 4)
            yield return Line("0.0.0.0:8080", "docker-proxy", 2301);
        if (vmId % 11 == 6)
            yield return Line("*:5201", "iperf3", 2402);
    }

    /// <summary>Ports of a Windows VM (netstat -ano -p TCP): RDP, SMB, WinRM, RPC; SQL Server or IIS depending on the number.</summary>
    private static IEnumerable<string> Netstat(int vmId)
    {
        yield return "";
        yield return "Connexions actives";
        yield return "";
        yield return "  Proto  Adresse locale         Adresse distante       État";
        yield return "  TCP    0.0.0.0:135            0.0.0.0:0              LISTENING       604";
        yield return "  TCP    0.0.0.0:445            0.0.0.0:0              LISTENING       4";
        yield return "  TCP    0.0.0.0:3389           0.0.0.0:0              LISTENING       1168";
        yield return "  TCP    0.0.0.0:5985           0.0.0.0:0              LISTENING       4";
        yield return "  TCP    0.0.0.0:49664          0.0.0.0:0              LISTENING       844";
        if (vmId % 2 == 0)
            yield return "  TCP    0.0.0.0:1433           0.0.0.0:0              LISTENING       2210";
        else
            yield return "  TCP    0.0.0.0:80             0.0.0.0:0              LISTENING       4";
        yield return "  TCP    10.0.0.5:49687         203.0.113.190:443         ESTABLISHED     3280";
    }

    private static IEnumerable<string> Tasklist(int vmId)
    {
        yield return "\"System\",\"4\",\"Services\",\"0\",\"156 Ko\"";
        yield return "\"svchost.exe\",\"604\",\"Services\",\"0\",\"12 345 Ko\"";
        yield return "\"svchost.exe\",\"1168\",\"Services\",\"0\",\"9 870 Ko\"";
        yield return "\"lsass.exe\",\"844\",\"Services\",\"0\",\"18 200 Ko\"";
        if (vmId % 2 == 0)
            yield return "\"sqlservr.exe\",\"2210\",\"Services\",\"0\",\"402 120 Ko\"";
    }
}
