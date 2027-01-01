using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>Tests: fate of a write sent to the fake Proxmox (<see cref="FakePveState.OnWrite" />).</summary>
internal enum WriteFault
{
    None,

    /// <summary>Refused before anything is done (500).</summary>
    Refused,

    /// <summary>Refused before anything is done: something else holds the lock of the machine (500).</summary>
    Locked,

    /// <summary>Done, then a 500 instead of its answer.</summary>
    AnswerLost
}

/// <summary>
///     Maintenance of a node, in the real Proxmox format: reboot (POST /nodes/{node}/status), writable Ceph flags
///     (PUT /cluster/ceph/flags/{flag}), and upgrade through the console like the "Upgrade" button (POST /nodes/{node}/termproxy cmd=upgrade,
///     then the terminal through /nodes/{node}/vncwebsocket: apt output, confirmation, "starting shell").
///     Realistic reboot: like a real node (pve-guests), it cleanly stops its VMs and containers before rebooting, without refusing;
///     the node is offline for a few moments (4 task durations), then comes back with a reset uptime, the newest installed
///     kernel, its onboot=1 VMs started again, and a few Ceph PGs to rebuild. It is the application that refuses to reboot a node that
///     still carries running VMs.
/// </summary>
public sealed partial class FakePveState
{
    private const string OldKernel = "6.14.8-2-pve";
    private const string NewKernel = "6.14.11-2-pve";

    private static readonly string[] _TermCommands = ["ceph_install", "login", "upgrade"];

    private readonly DateTimeOffset _Created = DateTimeOffset.UtcNow;

    /// <summary>Tests: nodes that do not come back after a reboot (stay offline).</summary>
    internal HashSet<string> NeverBackOn { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: nodes whose reboot or shutdown is refused (500), as long as they are listed.</summary>
    internal HashSet<string> PowerRefused { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: reads (GET) whose path contains this fragment fail (500 "got timeout") as long as it is set: cluster unreadable for a moment.</summary>
    internal volatile string? UnreadablePath;

    /// <summary>
    ///     Tests: as soon as a read (GET) whose path ends with <see cref="UnreadableAfter" /> arrives, <see cref="UnreadablePath" /> takes
    ///     the value of <see cref="UnreadableThen" />: cluster unreadable from a precise moment in a sequence of reads.
    /// </summary>
    internal volatile string? UnreadableAfter;

    internal volatile string? UnreadableThen;

    /// <summary>
    ///     Tests: tasks of this type end with this exit status instead of "OK" ("interrupted by signal": stopped by hand, their effect does not take
    ///     place; "WARNINGS: 1": done, with warnings).
    /// </summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, string> EndsAs { get; } = new(StringComparer.Ordinal);

    /// <summary>
    ///     Tests: called at each write (method, path), decides what happens to it. <see cref="WriteFault.AnswerLost" />: Proxmox did it, but
    ///     its answer never comes back (500), like an entry node that drops right after.
    /// </summary>
    internal volatile Func<string, string, WriteFault>? OnWrite;

    /// <summary>Tests: daemons that Ceph refuses to stop from now on ("osd.3"), in addition to those of the <see cref="FakePveOptions.CephNotOkToStop" /> option.</summary>
    internal volatile IReadOnlyList<string> CephBusyNow = [];

    /// <summary>Tests: "ceph-ok-to-stop" commands received (a cached read does not send it again).</summary>
    internal int CephOkToStopCalls;
    private readonly HashSet<string> _UpgradedNodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _NewKernelNodes = new(StringComparer.Ordinal);
    private readonly HashSet<(string Node, string Package)> _UpdatedAlone = [];
    private readonly Dictionary<string, string> _RunningKernels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _NodeReturns = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Node, int Port, DateTimeOffset Expires)> _TermTickets = new(StringComparer.Ordinal);

    /// <summary>
    ///     Tickets of a node's shell (termproxy without a command, or cmd=login): true when Proxmox would only open /bin/login (account outside the
    ///     pam realm, or FAKEPVE_SHELL_LOGIN), false for a simulated root shell.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _TermShells = new(StringComparer.Ordinal);

    /// <summary>Shell of this ticket (removed: single use): null if it is not one, otherwise whether it opens on the login prompt.</summary>
    internal bool? TakeShellTicket(string ticket) => _TermShells.TryRemove(ticket, out var login) ? login : null;
    private DateTimeOffset? _CephRecoveryUntil;
    private HashSet<string>? _HaMaintenanceNodes;

    /// <summary>Nodes in HA maintenance: initially those of the options, then those set by <see cref="SetHaMaintenance" />.</summary>
    private HashSet<string> _HaMaintenance => _HaMaintenanceNodes ??= new HashSet<string>(Options.HaMaintenanceNodes, StringComparer.Ordinal);

    /// <summary>Node upgraded through the console: no more pending packages.</summary>
    internal bool IsUpgraded(string node) => _UpgradedNodes.Contains(node);

    /// <summary>Running kernel: the old one, until the reboot that follows the installation of the new one.</summary>
    internal string RunningKernel(string node) => _RunningKernels.GetValueOrDefault(node, OldKernel);

    /// <summary>
    ///     New kernel installed: the last node of the scenario (updated, to be rebooted; in the lively demo, that of the Metz cluster only),
    ///     and those updated here with a pending kernel.
    /// </summary>
    internal bool NewKernelInstalled(string node) =>
        (_Nodes.Count > 1 && _Nodes[^1].Name == node && (!Options.LiveDemo || Options.Seed == MetzSeed)) || _NewKernelNodes.Contains(node);

    /// <summary>Ceph recovery in progress: that of the scenario (duration from the options, endless by default), or the one that follows a node coming back.</summary>
    private bool CephRecovering() =>
        DateTimeOffset.UtcNow < (_CephRecoveryUntil ??= Options.CephRecovery is { } recovery ? _Created + recovery : DateTimeOffset.MaxValue);

    /// <summary>PGs per state: an offline node leaves a third of the PGs "undersized", a recovery leaves a few "recovering".</summary>
    private const int CephUndersizedPgs = 54;

    /// <summary>PGs moved just after an OSD goes out.</summary>
    private const int CephBackfillingPgs = 12;

    /// <summary>
    ///     An offline node still carries "in" OSDs: their copies are missing (undersized PGs). Once its OSDs are out, Ceph has copied
    ///     elsewhere (dead node drained before its removal).
    /// </summary>
    private bool CephHostDown() =>
        _Nodes.Any(n => !n.Online && (!ScenarioCeph || CephOsdDefs().Any(d => d.Node == n.Name && !d.Out)));

    private List<Dictionary<string, object?>> CephPgStates()
    {
        static Dictionary<string, object?> State(string name, int count) => new() { ["state_name"] = name, ["count"] = count };
        if (CephHostDown())
            return [State("active+clean", 161 - CephUndersizedPgs), State("active+undersized+degraded", CephUndersizedPgs)];
        // OSD taken out recently (node removal, recreation): Ceph moves its PGs for the duration of a task.
        if (CephOsdDefs().Any(d => d.Out && d.OutAt is { } outAt && DateTimeOffset.UtcNow - outAt < Options.TaskDuration))
            return [State("active+clean", 161 - CephBackfillingPgs), State("active+remapped+backfilling", CephBackfillingPgs)];
        // New rule of a pool: Ceph takes it late, then moves its PGs (FAKEPVE_CEPH_REMAP_LAG).
        if (_CephRemapAt is { } remapAt && DateTimeOffset.UtcNow >= remapAt && DateTimeOffset.UtcNow < remapAt.AddSeconds(Options.CephRemapLag))
            return [State("active+clean", 161 - CephBackfillingPgs), State("active+remapped+backfilling", CephBackfillingPgs)];
        if (CephIncident() is { } incident && incident.PgsDegraded + incident.PgsInactive > 0)
        {
            return new[]
                {
                    State("active+clean", 161 - incident.PgsDegraded - incident.PgsInactive), State("active+undersized+degraded", incident.PgsDegraded),
                    State("undersized+degraded+peered", incident.PgsInactive)
                }
                .Where(s => (int)s["count"]! > 0).ToList();
        }

        return CephRecovering()
            ? [State("active+clean", 158), State("active+recovering+degraded", 2), State("active+recovery_wait+degraded", 1)]
            : [State("active+clean", 161)];
    }

    /// <summary>Tests: the VMs and containers of a node stopped (node drained, still online).</summary>
    internal void StopGuestsOn(string node)
    {
        lock (_Lock)
        {
            foreach (var g in _Guests.Where(g => g.Node == node))
                g.Status = "stopped";
        }
    }

    /// <summary>POST /nodes/{node}/status (command=reboot|shutdown), Sys.PowerMgmt privilege; null response like Proxmox.</summary>
    internal void NodeCommand(string node, string? command)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            TickNodes();
            EnsureAllowed($"/nodes/{node}", "Sys.PowerMgmt");
            if (command is not ("reboot" or "shutdown"))
                throw FakePveException.Param("command", $"value '{command}' does not have a value in the enumeration 'reboot, shutdown'");
            var target = _Nodes.First(n => n.Name == node);
            if (!target.Online)
                throw new FakePveException(595, $"Connection refused (node '{node}' is offline)");
            if (PowerRefused.Contains(node))
                throw new FakePveException(500, $"command '{command}' failed");

            // Like pve-guests when the node stops: clean stop of the VMs and containers (running tasks on the node stop with it).
            foreach (var g in _Guests.Where(g => g.Node == node && g.Status != "stopped"))
            {
                g.Status = "stopped";
                g.Lock = null;
                _StoppedWithNode.Add(g.VmId);
            }

            // Node tasks cut off with it: no effect, "unexpected status" when it comes back, like Proxmox (the process is dead).
            foreach (var task in _Tasks.Where(t => t.Node == node && !t.Finished))
            {
                task.Finished = true;
                task.End = DateTimeOffset.UtcNow;
                task.ExitStatus = "unexpected status";
            }

            target.Online = false;
            // A rebooted node comes back on its own; a shut down node stays offline until powered on again (PowerOn, or the demo option that
            // plays the person who turns it on).
            if (command == "reboot")
            {
                if (!NeverBackOn.Contains(node))
                    _NodeReturns[node] = DateTimeOffset.UtcNow + Options.TaskDuration * 4;
            }
            else if (Options.PowerOnAfterShutdown is { } after)
                _NodeReturns[node] = DateTimeOffset.UtcNow + after;
        }
    }

    private readonly List<int> _StoppedWithNode = [];

    /// <summary>
    ///     Node shut down, rebooting or cut off from the network: requests targeting it fail (595, <see cref="FakePveApp" />).
    /// </summary>
    public bool IsOffline(string node)
    {
        lock (_Lock)
        {
            TickNodes();
            return _CutOff.Contains(node) || _Nodes.FirstOrDefault(n => n.Name == node) is { Online: false };
        }
    }

    private readonly HashSet<string> _CutOff = new(StringComparer.Ordinal);

    /// <summary>
    ///     Network outage of a node (tests): it keeps running, its tasks run to completion, but no request reaches it any more (595)
    ///     until <paramref name="cut" /> is false.
    /// </summary>
    public void CutNetwork(string node, bool cut = true)
    {
        lock (_Lock)
        {
            if (cut)
                _CutOff.Add(node);
            else
                _CutOff.Remove(node);
        }
    }

    /// <summary>VMs still running when their node went down (stopped by it, not by the application), for the tests.</summary>
    public IReadOnlyList<int> GuestsStoppedWithTheirNode()
    {
        lock (_Lock)
            return [.. _StoppedWithNode];
    }

    /// <summary>
    ///     Powers a shut down node back on (IPMI, button: outside the Proxmox API), for the tests: it comes back online with a reset uptime,
    ///     as after a reboot.
    /// </summary>
    public void PowerOn(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            _NodeReturns.Remove(node);
            if (!_Nodes.First(n => n.Name == node).Online)
                BringBack(node, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    ///     Power cut of a node (availability tests): offline for the cluster, without a clean stop or return on its own, until
    ///     <see cref="PowerOn" />.
    /// </summary>
    public void PowerOff(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            _NodeReturns.Remove(node);
            _Nodes.First(n => n.Name == node).Online = false;
        }
    }

    /// <summary>Return of rebooted nodes (called under lock at each read of the cluster state).</summary>
    private void TickNodes()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (node, _) in _NodeReturns.Where(r => r.Value <= now).ToList())
        {
            _NodeReturns.Remove(node);
            BringBack(node, now);
        }
    }

    /// <summary>
    ///     Returning node: online, uptime reset, newest installed kernel, onboot=1 VMs started again (a VM under HA follows the state
    ///     asked of HA, never onboot: stopped by HA, it stays so), PGs to rebuild.
    /// </summary>
    private void BringBack(string node, DateTimeOffset now)
    {
        var back = _Nodes.First(n => n.Name == node);
        back.Online = true;
        back.StartedAt = now;
        _RunningKernels[node] = NewKernelInstalled(node) ? NewKernel : OldKernel;
        Shell(node).Rebooted(InitialGovernor(node));
        ApplyNicPins(node);
        foreach (var g in _Guests.Where(g => g.Node == node && !g.Template && g.Status == "stopped"))
        {
            var wanted = _Ha.FirstOrDefault(h => h.Sid == g.Sid) is { } ha ? ha.State == "started" : g.Config.GetValueOrDefault("onboot") == "1";
            if (wanted)
                Start(g);
        }
        // The node's OSDs come back: a few PGs to rebuild, for the duration of two tasks.
        _CephRecoveryUntil = now + Options.TaskDuration * 2;
    }

    /// <summary>
    ///     Puts a node into HA maintenance or takes it out ("ha-manager crm-command node-maintenance enable|disable", with no API endpoint in
    ///     Proxmox), for the tests: the person who runs the command. Read by cluster/ha/status/current ("maintenance mode").
    /// </summary>
    public void SetHaMaintenance(string node, bool on)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (on)
                _HaMaintenance.Add(node);
            else
                _HaMaintenance.Remove(node);
        }
    }

    /// <summary>GET /cluster/ceph/flags/{flag}: 1 if set, 0 otherwise.</summary>
    internal int CephFlag(string flag)
    {
        lock (_Lock)
        {
            EnsureCeph();
            EnsureFlag(flag);
            return _CephFlags.Contains(flag) ? 1 : 0;
        }
    }

    /// <summary>PUT /cluster/ceph/flags/{flag} (value=1|0), Sys.Modify privilege on /; null response.</summary>
    internal void SetCephFlag(string flag, string? value)
    {
        lock (_Lock)
        {
            EnsureCeph();
            EnsureFlag(flag);
            EnsureAllowed("/", "Sys.Modify");
            if (value is not ("0" or "1" or "true" or "false"))
                throw FakePveException.Param("value", "property is missing");
            if (value is "1" or "true")
            {
                _CephFlags.Add(flag);
                // Demo: preparing a maintenance (noout) triggers the scripted Ceph incident, if there is one.
                if (flag == "noout")
                    StartScenarioIncident();
            }
            else
                _CephFlags.Remove(flag);
        }
    }

    /// <summary>
    ///     PUT /cluster/ceph/flags ("Set/Unset multiple ceph flags at once"): one 0/1 boolean per flag, Sys.Modify privilege on /; like
    ///     Proxmox, a "cephsetflags" task writes the flags and its UPID is returned. No flag: refused.
    /// </summary>
    internal string SetCephFlags(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureCeph();
            EnsureAllowed("/", "Sys.Modify");
            var changes = new List<(string Flag, bool Value)>();
            foreach (var (flag, value) in form)
            {
                EnsureFlag(flag);
                if (value is not ("0" or "1"))
                    throw FakePveException.Param($"{flag}", $"type check ('boolean') failed - got '{value}'");
                changes.Add((flag, value == "1"));
            }

            if (changes.Count == 0)
                throw new FakePveException(500, "will not set/unset any flag");
            var node = _Nodes.FirstOrDefault(n => n.Online)?.Name ?? _Nodes[0].Name;
            return NewTask(node, "cephsetflags", "", () =>
            {
                foreach (var (flag, value) in changes)
                {
                    if (value)
                        _CephFlags.Add(flag);
                    else
                        _CephFlags.Remove(flag);
                }
            }, $"{string.Join(", ", changes.Select(c => $"{(c.Value ? "set" : "unset")} {c.Flag}"))}", TimeSpan.FromSeconds(1));
        }
    }

    private static void EnsureFlag(string flag)
    {
        if (_CephFlagList.All(f => f.Name != flag))
        {
            throw FakePveException.Param("flag", $"value '{flag}' does not have a value in the enumeration '{string.Join(", ", _CephFlagList.Select(f => f.Name))}'");
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/termproxy: terminal session (port, single-use ticket, 30 s), Sys.Console privilege on /nodes/{node}.
    ///     Like Proxmox ("Restricted to users on realm 'pam'"): refused if the token's account is not of the pam realm, and cmd=upgrade
    ///     (pveupgrade, "Upgrade" button of its interface) refused outside root@pam. More permissive than Proxmox, which only runs it for
    ///     root@pam in session (a token, even of root@pam, gets /bin/login there without an error): the fake plays it for a root@pam token,
    ///     to test the NodeUpgradeRunner session. The application never offers this mode with a token. cmd=ceph_install (pveceph install,
    ///     Configure Ceph tool) is played for any token, for the demo; FAKEPVE_CEPH_INSTALL_LOGIN makes it open /bin/login, like Proxmox.
    ///     Without a command (or cmd=login), the node shell (<see cref="FakeShellTerminal" />): login prompt outside the pam realm, like
    ///     Proxmox; simulated root shell for a token of the pam realm (more permissive than Proxmox), except with FAKEPVE_SHELL_LOGIN.
    /// </summary>
    internal Dictionary<string, object?> TermProxy(string node, string? cmd)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            TickNodes();
            if (!_Nodes.First(n => n.Name == node).Online)
                throw new FakePveException(595, $"Connection refused (node '{node}' is offline)");
            EnsureAllowed($"/nodes/{node}", "Sys.Console");
            var user = Options.TokenId.Split('!')[0];
            var cephInstall = cmd == "ceph_install";
            // Node shell (without a command, or login): like Proxmox, /bin/login outside the pam realm; simulated root shell for root@pam.
            var shell = cmd is null or "login";
            if (!cephInstall && !shell && !user.EndsWith("@pam", StringComparison.Ordinal))
                throw new FakePveException(403, "Permission check failed (realm != pam)");
            if (cmd is not null && !_TermCommands.Contains(cmd, StringComparer.Ordinal))
                throw FakePveException.Param("cmd", $"value '{cmd}' does not have a value in the enumeration '{string.Join(", ", _TermCommands)}'");
            if (!cephInstall && !shell && user != "root@pam")
                throw new FakePveException(403, "Permission check failed (user != root@pam)");

            var ticket = "PVEVNC:" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            var port = 5900 + _TermTickets.Count % 100;
            _TermTickets[ticket] = (node, port, DateTimeOffset.UtcNow.AddSeconds(30));
            if (cephInstall)
                _TermCephInstalls[ticket] = node;
            if (shell)
                _TermShells[ticket] = Options.ShellLogin || !user.EndsWith("@pam", StringComparison.Ordinal);
            var upid = string.Create(CultureInfo.InvariantCulture,
                $"UPID:{node}:{++_Pid:X8}:{_Pid * 7:X8}:{DateTimeOffset.UtcNow.ToUnixTimeSeconds():X8}:vncshell::{Options.TokenId}:");
            return new Dictionary<string, object?> { ["port"] = port, ["ticket"] = ticket, ["upid"] = upid, ["user"] = Options.TokenId };
        }
    }

    /// <summary>Terminal ticket valid for this node and this port (single use).</summary>
    internal bool TakeTermTicket(string node, int port, string ticket) =>
        _TermTickets.TryRemove(ticket, out var session) && session.Node == node && session.Port == port && session.Expires >= DateTimeOffset.UtcNow;

    /// <summary>Packages the upgrade will install (empty: node up to date).</summary>
    internal IReadOnlyList<string> PendingPackages(string node) =>
        AptUpdates(node).Select(p => (string)p["Package"]!).ToList();

    /// <summary>
    ///     GET /cluster/options: the options that are set (datacenter.cfg), in the Proxmox format; an option never set is absent. Without
    ///     Sys.Audit, Proxmox keeps three of them and does not say so.
    /// </summary>
    internal Dictionary<string, object?> ClusterOptions()
    {
        lock (_Lock)
        {
            var options = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddConfigOptions(options);
            return Denied.Contains("Sys.Audit", StringComparer.Ordinal)
                ? options.Where(o => o.Key is "console" or "tag-style" or "token-policy").ToDictionary(StringComparer.Ordinal)
                : options;
        }
    }

    /// <summary>PUT /cluster/options: any option of the schema (ha, migration, bwlimit, tag-style…) and their removal ("delete").</summary>
    internal void SetClusterOptions(IReadOnlyDictionary<string, string> form) => SetConfigOptions(form);

    private readonly ConcurrentDictionary<string, FakeNodeShell> _Shells = new(StringComparer.Ordinal);

    /// <summary>Governors offered by the simulated cpufreq driver (intel_pstate in passive mode).</summary>
    private static readonly string[] _Governors = ["conservative", "ondemand", "userspace", "powersave", "performance", "schedutil"];

    /// <summary>
    ///     Kernel governor at startup: performance, except the last node of the scenario, left in powersave ("CPU governor" item of the
    ///     demo; in the lively demo, on the Lyon lab only).
    /// </summary>
    internal string InitialGovernor(string node) =>
        _Nodes.Count > 1 && _Nodes[^1].Name == node && (!Options.LiveDemo || Options.Seed == 2) ? "powersave" : "performance";

    /// <summary>Script version that returns the real outcome of an upgrade already running (before: "succeeded" whatever happens).</summary>
    private const int NodeUpgradeOutcomeSince = 28;

    /// <summary>
    ///     Tests: nodes whose upgrade (wilco-upgrade unit) is already running at the next "upgrade", and whether it ends in failure.
    /// </summary>
    internal ConcurrentDictionary<string, bool> UpgradeAlreadyRunning { get; } = new(StringComparer.Ordinal);

    /// <summary>Nodes where packages are being installed outside the SSH key (set by a test): "packages-busy" answers 1.</summary>
    internal ConcurrentDictionary<string, bool> PackagesBusy { get; } = new(StringComparer.Ordinal);

    /// <summary>Tests: answer of a node to a command (its first word), instead of the simulated script.</summary>
    internal ConcurrentDictionary<(string Node, string Command), Func<FakeShellAnswer>> SshAnswers { get; } = new();

    /// <summary>Simulated wilco-maint script of the node (version from the options at the start).</summary>
    internal FakeNodeShell Shell(string node) =>
        _Shells.GetOrAdd(node, n =>
        {
            // Same address as the node's vmbr0 interface (Network): SiteNet(graine, 0).{11, 12…}.
            var rank = Math.Max(0, _Nodes.FindIndex(x => x.Name == n));
            return new FakeNodeShell(n, "pve", Options.SshScriptVersion, InitialGovernor(n), _Governors, new FakeRouteSite(Options.Seed, 11 + rank, rank));
        });

    /// <summary>
    ///     Demo: command of the wilco maintenance SSH key (the node's wilco-maint script), played without SSH:
    ///     "upgrade" (packages installed, like the console; the subscription banner comes back with proxmox-widget-toolkit), "ha-enable" /
    ///     "ha-disable" (HA maintenance); the others ("check", "facts", "self-update", "governor", "nag-remove", "route") by the simulated
    ///     script of the node (<see cref="FakeNodeShell" />). Response: exit code, fixed host fingerprint of the node, output.
    /// </summary>
    internal object FakeSsh(string node, string? command, string? input = null)
    {
        // Spare node, not yet in the cluster (adding a node).
        if (SpareSsh(node, command, input) is { } spare)
            return spare;
        EnsureNode(node);
        var hostKey = $"SHA256:fake-{node}-host-key";
        object Answer(int exit, params string[] output) => new { exit, hostKey, output };
        // Command this script does not know (same version as Wilco, older content): refused like the real script.
        if (command?.Split(' ')[0] is { } word && Shell(node).Unknown.Contains(word))
            return Answer(2, $"commande refusée : {command}");
        if (SshAnswers.TryGetValue((node, command?.Split(' ')[0] ?? ""), out var set))
        {
            var said = set();
            return new { exit = said.Exit, hostKey, output = said.Output, errors = said.Errors };
        }

        // Automatic firewall rollback (FakePveState.PareFeuGarde); outages of the tests first.
        if (FwGuardSsh(node, command) is { } fwGuard)
            return new { exit = fwGuard.Exit, hostKey, output = fwGuard.Output };
        // Automatic rollback of the network applied through the API (FakePveState.ReseauGarde).
        if (NetGuardSsh(node, command) is { } netGuard)
            return new { exit = netGuard.Exit, hostKey, output = netGuard.Output };
        // Preparation of the new host, once in the cluster (FakePveState.NouvelHote).
        lock (_Lock)
        {
            if (OnboardingSsh(node, command, input, Answer) is { } onboarding)
                return onboarding;
        }

        // Pinned names of physical network cards (FakePveState.EpinglageCartes).
        if (NicPinSsh(node, command) is { } nicPin)
            return new { exit = nicPin.Exit, hostKey, output = nicPin.Output, errors = nicPin.Errors };
        // Docker key deployed by the guest agent (FakePveState.GuestRun).
        if (GuestRunSsh(node, command) is { } guestRun)
            return new { exit = guestRun.Exit, hostKey, output = guestRun.Output, errors = guestRun.Errors };
        // Windows Defender of a Windows VM (FakePveState.Defender).
        if (DefenderSsh(node, command) is { } defender)
            return new { exit = defender.Exit, hostKey, output = defender.Output, errors = defender.Errors };
        // Major release upgrade of a Debian VM and of Proxmox VE 8 → 9 (FakePveState.MonteeVersion).
        if (DistUpgradeSsh(node, command) is { } distUpgrade)
            return new { exit = distUpgrade.Exit, hostKey, output = distUpgrade.Output, errors = distUpgrade.Errors };
        // Package updates inside the VMs (FakePveState.Paquets).
        if (PackagesSsh(node, command) is { } guestPackages)
            return new { exit = guestPackages.Exit, hostKey, output = guestPackages.Output, errors = guestPackages.Errors };
        // QEMU agent snippet of new VMs (FakePveState.AgentQemu).
        if (SnippetSsh(node, command) is { } snippet)
            return new { exit = snippet.Exit, hostKey, output = snippet.Output, errors = snippet.Errors };
        // ISO renamed on the node (FakePveState.IsoRename).
        if (DirCreateSsh(node, command) is { } dirCreate)
            return dirCreate;
        if (IsoRenameSsh(node, command) is { } isoRename)
            return new { exit = isoRename.Exit, hostKey, output = isoRename.Output, errors = isoRename.Errors };
        // ISO copied to another storage of the node (FakePveState.IsoMove).
        if (IsoMoveSsh(node, command) is { } isoMove)
            return new { exit = isoMove.Exit, hostKey, output = isoMove.Output, errors = isoMove.Errors };
        // Free user-data of a VM (FakePveState.UserData).
        if (UserDataSsh(node, command, input) is { } userData)
            return new { exit = userData.Exit, hostKey, output = userData.Output, errors = userData.Errors };
        // Ceph packages of the node updated without restarting a service (FakePveState.CephAlign).
        if (CephUpgradeSsh(node, command) is { } cephUpgrade)
            return new { exit = cephUpgrade.Exit, hostKey, output = cephUpgrade.Output, errors = cephUpgrade.Errors };

        // Ceph daemon crashes read and archived (FakePveState.CephCrash).
        if (CephCrashSsh(node, command) is { } cephCrash)
            return new { exit = cephCrash.Exit, hostKey, output = cephCrash.Output, errors = cephCrash.Errors };

        // Repairing a PG, deep scrub, size quota of pools (FakePveState.CephPool).
        if (CephPoolSsh(node, command) is { } cephPool)
            return new { exit = cephPool.Exit, hostKey, output = cephPool.Output, errors = cephPool.Errors };
        // Ceph destruction allowed for the duration of an action (FakePveState.CephDestroy).
        if (CephPoolDeleteSsh(node, command) is { } poolDelete)
            return new { exit = poolDelete.Exit, hostKey, output = poolDelete.Output, errors = poolDelete.Errors };

        // Past BlueStore slow operations, lifetime read and alert muted (FakePveState.CephSlowOps).
        if (CephMuteSsh(node, command) is { } cephMute)
            return new { exit = cephMute.Exit, hostKey, output = cephMute.Output, errors = cephMute.Errors };

        // Read command suggested by the AI, "Run" (FakePveState.CommandesIa).
        if (AiCommandSsh(node, command) is { } readOnly)
            return new { exit = readOnly.Exit, hostKey, output = readOnly.Output, errors = readOnly.Errors };

        // Ceph consistency (folders and services read, folder set aside, ceph.conf rewritten), FakePveState.CephCoherence.
        // Second corosync link (address test, read and write of corosync.conf), FakePveState.Corosync.
        if (CorosyncSsh(node, command, input) is { } corosync)
            return new { exit = corosync.Exit, hostKey, output = corosync.Output, errors = corosync.Errors };

        // Hardware disk encryption (SED), FakePveState.Sed.
        if (SedSsh(node, command) is { } sed)
            return new { exit = sed.Exit, hostKey, output = sed.Output, errors = sed.Errors };

        // Kernels, /boot, memory, vhost, safe Ceph stop, MDS, features of a CT: FakePveState.BootCeph.
        if (BootCephSsh(node, command) is { } bootCeph)
            return new { exit = bootCeph.Exit, hostKey, output = bootCeph.Output, errors = bootCeph.Errors };

        // Make room (Ceph): read, RBD trash, balancer, FakePveState.CephCleanup.
        if (CephCleanupSsh(node, command) is { } cleanup)
            return new { exit = cleanup.Exit, hostKey, output = cleanup.Output, errors = cleanup.Errors };

        // CRUSH rules of the Ceph page (create, remove, rename), FakePveState.CrushRules.
        if (CrushRulesSsh(node, command) is { } crush)
            return new { exit = crush.Exit, hostKey, output = crush.Output, errors = crush.Errors };

        // Verbs of the Health actions (corosync, QDevice, ZFS, LVM-thin, SMART, PBS, replication, system disk), FakePveState.SanteGestes.
        if (HealthGesturesSsh(node, command) is { } gesture)
            return new { exit = gesture.Exit, hostKey, output = gesture.Output, errors = gesture.Errors };

        if (CephCoherenceSsh(node, command, input) is { } cephCoherence)
            return new { exit = cephCoherence.Exit, hostKey, output = cephCoherence.Output, errors = cephCoherence.Errors };

        // Troubleshooting a stopped Ceph service (systemd state and log, reset-failed, restart), FakePveState.CephRescue.
        if (CephRescueSsh(node, command) is { } cephRescue)
            return new { exit = cephRescue.Exit, hostKey, output = cephRescue.Output, errors = cephRescue.Errors };

        // Live non-Ceph storage (zpool iostat, iostat -x), read without modifying anything (FakePveState.StorageIo).
        if (DiskIoSsh(node, command) is { } diskIo)
            return new { exit = diskIo.Exit, hostKey, output = diskIo.Output, errors = diskIo.Errors };

        switch (command)
        {
            case "ha-enable":
                SetHaMaintenance(node, true);
                return Answer(0);
            case "ha-disable":
                SetHaMaintenance(node, false);
                return Answer(0);
            // An upgrade already running (set by a test) is waited for, then its real outcome is returned.
            case "upgrade" when UpgradeAlreadyRunning.TryRemove(node, out var failed):
                if (failed && Shell(node).Version >= NodeUpgradeOutcomeSince)
                    return new { exit = 1, hostKey, output = new[] { "mise à jour déjà en cours : fin attendue" },
                        errors = new[] { "mise à jour en échec (code 1) : journalctl -u wilco-upgrade.service" } };
                return Answer(0, "mise à jour déjà en cours : fin attendue");
            case "upgrade":
            case { } only when only.StartsWith("upgrade-only ", StringComparison.Ordinal) && Shell(node).Version >= FakeScriptVersion.UpgradeOnlySince:
                var chosen = command == "upgrade" ? null : command["upgrade-only ".Length..].Split(',');
                var packages = PendingPackages(node).Where(p => chosen?.Contains(p) != false).ToList();
                var lines = new List<string> { "Hit:1 http://download.proxmox.com/debian/pve trixie InRelease", "Reading package lists...",
                    "Reading package lists...", "Building dependency tree...", "Calculating upgrade..." };
                lines.Add($"{packages.Count} upgraded, 0 newly installed, 0 to remove and 0 not upgraded.");
                foreach (var package in packages)
                    lines.AddRange([$"Unpacking {package} ...", $"Setting up {package} ..."]);
                var kernel = packages.Any(p => p.StartsWith("proxmox-kernel", StringComparison.Ordinal));
                if (chosen is null)
                {
                    CompleteUpgrade(node, kernel);
                    Shell(node).ToolkitReinstalled();
                }
                else
                {
                    CompleteUpgradeOnly(node, packages, kernel);
                }

                return Answer(0, [.. lines]);
            // Read: "join-facts <ip>" from a cluster node also serves as a ping (new VM): answers a running VM
            // that has this address, a node, or an address ending in .250 (device outside the inventory, for the demo).
            case { } facts when facts.StartsWith("join-facts ", StringComparison.Ordinal) && Shell(node).Version >= 12:
                var reach = Answers(facts[11..]);
                return Answer(0, $"pve={((Dictionary<string, object?>)Version())["version"]}", "guests=0", "cluster=1", $"reach={(reach ? 1 : 0)}");
            // Installed packages of the node (host vulnerabilities, FakeSoftware.HostLines).
            case "packages-busy" when Shell(node).Version >= FakeScriptVersion.PackagesBusySince:
                return Answer(0, $"packages-busy={(PackagesBusy.ContainsKey(node) ? 1 : 0)}");
            case "host-packages" when Shell(node).Version >= 36:
                return Answer(0, [.. FakeSoftware.HostLines()]);
            case { } listen when listen.StartsWith("listen ", StringComparison.Ordinal) && Shell(node).Version >= 4:
                var read = Listen(node, listen[7..]);
                return Answer(read.Exit, [.. read.Output]);
            // pveceph osd create /dev/<disque> and osd destroy <n°> --cleanup 1, as root, arguments checked as the script does.
            case { } create when create.StartsWith("osd-create ", StringComparison.Ordinal) && Shell(node).Version >= 6:
                // "disk:class:encrypted" (class hdd, ssd, nvme or _; encrypted 0 or 1).
                var options = create[11..].Split(':');
                var disk = options[0];
                // ":db:wal" afterwards (whole disks or "_", never the OSD's disk).
                if (!OsdDiskRegex().IsMatch(disk) || (options.Length != 1 && (Shell(node).Version < 12 || options.Length is not (3 or 5)
                        || options[1] is not ("_" or "hdd" or "ssd" or "nvme") || options[2] is not ("0" or "1")))
                    || (options.Length == 5 && (Shell(node).Version < 64 || options[3..].Any(o => o == disk || (o != "_" && !OsdDiskRegex().IsMatch(o))))))
                    return Answer(2, $"commande refusée : {command}");
                var created = CephCreateOsdAsRoot(node, "/dev/" + disk, options.Length == 3 && options[1] != "_" ? options[1] : null);
                if (created.Exit == 0)
                    MarkCephDiskEncrypted(node, "/dev/" + disk, options.Length >= 3 && options[2] == "1");
                return Answer(created.Exit, [.. created.Output]);
            case { } destroy when destroy.StartsWith("osd-destroy ", StringComparison.Ordinal) && Shell(node).Version >= 6:
                var id = destroy[12..];
                if (!OsdIdRegex().IsMatch(id))
                    return Answer(2, $"commande refusée : {command}");
                var destroyed = CephDestroyOsdAsRoot(node, int.Parse(id, CultureInfo.InvariantCulture), cleanup: true);
                return Answer(destroyed.Exit, [.. destroyed.Output]);
            // Ceph site of the node and placement rules across sites; "site/zone" and the 2z rule. Arguments
            // checked as the script does; a name already borne by a node (host bucket) is refused.
            case { } site when site.StartsWith("crush-site ", StringComparison.Ordinal) && Shell(node).Version >= 7:
                var parts = site[11..].Split('/');
                if (site[11..] == "_")
                    return Answer(0, [.. CephMoveToSite(node, "_").Output]);
                if (parts.Length > (Shell(node).Version >= 8 ? 2 : 1) || parts.Any(p => !CrushSiteRegex().IsMatch(p) || p == "default") || parts.Distinct(StringComparer.Ordinal).Count() < parts.Length)
                    return Answer(2, $"commande refusée : {command}");
                if (parts.FirstOrDefault(p => _Nodes.Any(n => n.Name == p)) is { } taken)
                    return Answer(3, $"{taken} : déjà un bucket host");
                var placed = CephMoveToSite(node, parts[0], parts.Length > 1 ? parts[1] : null);
                return Answer(placed.Exit, [.. placed.Output]);
            case { } rule when rule.StartsWith("crush-rule ", StringComparison.Ordinal) && Shell(node).Version >= 7:
                if (!(Shell(node).Version >= 8 ? CrushRuleRegex().IsMatch(rule[11..]) : rule[11..] is "1" or "2"))
                    return Answer(2, $"commande refusée : {command}");
                var made = CephCreateSiteRule(rule[11..]);
                return Answer(made.Exit, [.. made.Output]);
            // Application rules that no pool uses removed from the map.
            case "crush-rule-prune" when Shell(node).Version >= 13:
                var pruned = CephPruneSiteRules();
                return Answer(pruned.Exit, [.. pruned.Output]);
            // Removes from the cluster another node, offline and without VMs (pvecm delnode, then /etc/pve/nodes/<nœud> cleaned up).
            case { } delnode when delnode.StartsWith("delnode ", StringComparison.Ordinal) && Shell(node).Version >= 9:
                var removed = DeleteClusterNode(node, delnode[8..]);
                return Answer(removed.Exit, [.. removed.Output]);
            // The rest of a node removal (configuration of a dead node's VMs, purge of an OSD, traces), checked like the script.
            case { } confs when confs.StartsWith("guest-confs ", StringComparison.Ordinal) && Shell(node).Version >= 10:
                var confsRead = GuestConfs(node, confs[12..]);
                return Answer(confsRead.Exit, [.. confsRead.Output]);
            case { } move when move.StartsWith("conf-move ", StringComparison.Ordinal) && Shell(node).Version >= 10:
                var moved = MoveGuestConfig(node, move[10..]);
                return Answer(moved.Exit, [.. moved.Output]);
            case { } drop when drop.StartsWith("conf-drop ", StringComparison.Ordinal) && Shell(node).Version >= 10:
                var dropped = DropGuestConfig(node, drop[10..]);
                return Answer(dropped.Exit, [.. dropped.Output]);
            case { } purge when purge.StartsWith("osd-purge ", StringComparison.Ordinal) && Shell(node).Version >= 10:
                var purged = PurgeOsd(purge[10..]);
                return Answer(purged.Exit, [.. purged.Output]);
            case { } forget when forget.StartsWith("node-forget ", StringComparison.Ordinal) && Shell(node).Version >= 10:
                var forgot = ForgetNode(node, forget[12..]);
                return Answer(forgot.Exit, [.. forgot.Output]);
            // Self-signed certificate of the node regenerated (pvecm updatecerts --force), interface reloaded.
            case "updatecerts" when Shell(node).Version >= 12:
                var renewed = UpdateCerts(node);
                return Answer(renewed.Exit, [.. renewed.Output]);
            // Lock left on a VM of this removed node (qm or pct unlock), number checked as the script does.
            case { } unlock when unlock.StartsWith("unlock ", StringComparison.Ordinal) && Shell(node).Version >= 14:
                var unlocked = Unlock(node, unlock[7..]);
                return Answer(unlocked.Exit, [.. unlocked.Output]);
            // Folders of the node (fleecing of a backup), read without modifying anything, path checked as the script does.
            case { } dirs when dirs.StartsWith("dirs ", StringComparison.Ordinal) && Shell(node).Version >= 16:
                var listed = Dirs(node, dirs[5..]);
                return Answer(listed.Exit, [.. listed.Output]);
            // Helper-Scripts script played (container created from the node's template and started), argument checked like the script.
            case { } helper when helper.StartsWith("helper-lxc ", StringComparison.Ordinal) && Shell(node).Version >= FakeScriptVersion.HelperScriptSince:
                var ran = HelperScriptRun(node, helper[11..]);
                return Answer(ran.Exit, [.. ran.Output]);
            // Configuration from the host to the PBS (proxmox-backup-client), read without modifying anything on the node; then a copy
            // put alongside in /root/restauration-jj-mm. Arguments checked as the script does.
            case { } backup when backup.StartsWith("host-backup ", StringComparison.Ordinal) && Shell(node).Version >= 19:
                var saved = HostBackup(node, backup[12..]);
                return Answer(saved.Exit, [.. saved.Output]);
            case { } restore when restore.StartsWith("host-restore ", StringComparison.Ordinal) && Shell(node).Version >= 19:
                var restored = HostRestore(node, restore[13..]);
                return Answer(restored.Exit, [.. restored.Output]);
            default:
                var answer = Shell(node).Run(command, input);
                return Answer(answer.Exit, [.. answer.Output]);
        }
    }

    /// <summary>Does an address answer the ping: running VM that has it (cloud-init "ip="), online node, or address ending in .250.</summary>
    private bool Answers(string ip)
    {
        if (ip.EndsWith(".250", StringComparison.Ordinal))
            return true;
        lock (_Lock)
        {
            return _Nodes.Any(n => n.Online && n.Ip == ip)
                   || _Guests.Any(g => g.Status == "running" && g.Config.Values.Any(v => v?.Contains($"ip={ip}/", StringComparison.Ordinal) == true));
        }
    }

    /// <summary>
    ///     SSH key commands that modify nothing: the only ones allowed for reading (GET nodes/{nœud}/fake-ssh), "route" and "listen"
    ///     with their argument.
    /// </summary>
    internal static bool ReadOnlySsh(string? command) =>
        command is "check" or "facts" or "client-ip" or "host-packages" or "packages-busy" or "nic-pin-check" or "dmi-memory" or "vhost-facts" || command?.StartsWith("ceph-ok-to-stop ", StringComparison.Ordinal) == true || command?.StartsWith("nic-pin-verify ", StringComparison.Ordinal) == true || command?.StartsWith("route ", StringComparison.Ordinal) == true || command?.StartsWith("listen ", StringComparison.Ordinal) == true
        || command?.StartsWith("guest-confs ", StringComparison.Ordinal) == true || command?.StartsWith("join-facts ", StringComparison.Ordinal) == true
        || command?.StartsWith("dirs ", StringComparison.Ordinal) == true || command?.StartsWith("host-backup ", StringComparison.Ordinal) == true
        || command == "host-facts" || command?.StartsWith("host-facts ", StringComparison.Ordinal) == true
        || command?.StartsWith("pkg-status ", StringComparison.Ordinal) == true || command?.StartsWith("pkg-pending ", StringComparison.Ordinal) == true
        || command?.StartsWith("disk-io ", StringComparison.Ordinal) == true || command?.StartsWith("ceph-diag ", StringComparison.Ordinal) == true || command == "ceph-layout" || command == "ceph-crash-list"
        || command?.StartsWith("ceph-config-get ", StringComparison.Ordinal) == true || command == "ceph-pool-quotas" || command == "ceph-space" || command == "root-pubkey"
        || command?.StartsWith("defender-status ", StringComparison.Ordinal) == true || command is "corosync-links" or "corosync-conf-read"
        || command?.StartsWith("corosync-ping ", StringComparison.Ordinal) == true || command?.StartsWith("dist-check ", StringComparison.Ordinal) == true || command == "pve8to9"
        || command == "boot-facts";

    /// <summary>End of the upgrade through the console: nothing pending any more, new kernel installed if it was waiting for one.</summary>
    internal void CompleteUpgrade(string node, bool kernel)
    {
        lock (_Lock)
        {
            _UpgradedNodes.Add(node);
            if (kernel)
                _NewKernelNodes.Add(node);
        }
    }

    /// <summary>End of "upgrade-only": these packages are no longer pending, the others still are.</summary>
    private void CompleteUpgradeOnly(string node, IEnumerable<string> packages, bool kernel)
    {
        lock (_Lock)
        {
            _UpdatedAlone.UnionWith(packages.Select(p => (node, p)));
            if (kernel)
                _NewKernelNodes.Add(node);
        }
    }
}

/// <summary>Maintenance routes of the fake Proxmox (FakePveState.Maintenance) and simulated pveupgrade terminal.</summary>
internal static class FakePveMaintenanceApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/nodes/{node}/status", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.NodeCommand(node, form.GetValueOrDefault("command"));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/ceph/flags", async (HttpRequest request) => FakePveApp.Data(state.SetCephFlags(await FakePveApp.FormAsync(request))));
        api.MapGet("/cluster/ceph/flags/{flag}", (string flag) => FakePveApp.Data(state.CephFlag(flag)));
        api.MapPut("/cluster/ceph/flags/{flag}", async (string flag, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.SetCephFlag(flag, form.GetValueOrDefault("value"));
            return FakePveApp.Data(null);
        });
        api.MapGet("/cluster/options", () => FakePveApp.Data(state.ClusterOptions()));
        api.MapPut("/cluster/options", async (HttpRequest request) =>
        {
            state.SetClusterOptions(await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        // Not a Proxmox API endpoint: the community-scripts catalogue (Helper-Scripts) played in the demo.
        api.MapGet("/fake-helper-scripts", (int? page, int? perPage) => FakePveApp.Data(FakePveState.HelperScriptCatalog(Math.Max(1, page ?? 1), perPage ?? 200)));
        // Not a Proxmox API endpoint: the maintenance SSH key played in the demo (Wilco:SimulatedNodeShell).
        api.MapPost("/nodes/{node}/fake-ssh", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            await state.CorosyncEditGateAsync(node, form.GetValueOrDefault("command"));
            var answer = state.FakeSsh(node, form.GetValueOrDefault("command"), form.GetValueOrDefault("input"));
            if (state.LoseSshAnswer.Remove((node, (form.GetValueOrDefault("command") ?? "").Split(' ')[0])))
                request.HttpContext.Abort();
            return FakePveApp.Data(answer);
        });
        // Read (check, facts, route): without an arming veto on the application side, like an API read.
        api.MapGet("/nodes/{node}/fake-ssh", (string node, string? command) => FakePveState.ReadOnlySsh(command)
            ? FakePveApp.Data(state.FakeSsh(node, command))
            : throw FakePveException.Param("command", $"'{command}' modifies the node: POST only"));
        api.MapPost("/nodes/{node}/termproxy", async (string node, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            return FakePveApp.Data(state.TermProxy(node, form.GetValueOrDefault("cmd")));
        });
        api.MapGet("/nodes/{node}/vncwebsocket", async (HttpContext context, string node, int port, string vncticket) =>
        {
            var cephInstall = state.TakeCephInstallTicket(vncticket);
            var shell = state.TakeShellTicket(vncticket);
            if (!state.TakeTermTicket(node, port, vncticket))
                throw new FakePveException(401, "invalid ticket");
            if (!context.WebSockets.IsWebSocketRequest)
                throw new FakePveException(400, "websocket upgrade required");
            var protocol = context.WebSockets.WebSocketRequestedProtocols.Contains("binary") ? "binary" : null;
            using var socket = await context.WebSockets.AcceptWebSocketAsync(protocol);
            if (cephInstall)
                await new FakeCephInstallTerminal(socket, state, node, vncticket).RunAsync(context.RequestAborted);
            else if (shell is { } login)
                await new FakeShellTerminal(socket, state, node, vncticket, login).RunAsync(context.RequestAborted);
            else
                await new FakeUpgradeTerminal(socket, state, node, vncticket).RunAsync(context.RequestAborted);
        });
    }
}

/// <summary>
///     Simulated terminal of "pveupgrade --shell": "user:ticket" authentication, realistic apt-get dist-upgrade output (with
///     ANSI sequences and carriage returns), "[Y/n]" confirmation expected, possible configuration file question (option
///     UpgradeConffilePrompt), then "starting shell" and a prompt; "exit" closes the session.
/// </summary>
internal sealed class FakeUpgradeTerminal(WebSocket socket, FakePveState state, string node, string ticket)
{
    private readonly byte[] _Buffer = new byte[4096];

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var auth = await ReceiveAsync(ct);
            if (auth is null || auth != $"{state.Options.TokenId}:{ticket}\n")
                return;
            await SendAsync("OK", ct);

            var packages = state.PendingPackages(node);
            await SendAsync("\u001b[?1034h" + Lines("Starting system upgrade: apt-get dist-upgrade", "Reading package lists... Done",
                "Building dependency tree... Done", "Reading state information... Done", "Calculating upgrade... Done"), ct);
            if (packages.Count == 0)
            {
                await SendAsync(Lines("0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "", "Your System is up-to-date", ""), ct);
                await FinishAsync(ct);
                return;
            }

            await SendAsync(Lines("The following packages will be upgraded:", "  " + string.Join(" ", packages),
                $"{packages.Count} upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "Need to get 112 MB of archives.",
                "After this operation, 12.3 MB of additional disk space will be used.") + "Do you want to continue? [Y/n] ", ct);
            var answer = await ReceiveInputAsync(ct);
            if (answer is null)
                return;
            if (!answer.StartsWith('y') && !answer.StartsWith('Y') && answer != "\r" && answer != "\n")
            {
                await SendAsync(Lines(answer.Trim(), "Abort."), ct);
                await FinishAsync(ct);
                return;
            }

            await SendAsync(answer.Trim() + "\r\n", ct);
            for (var i = 0; i < packages.Count; i++)
                await SendAsync($"Get:{i + 1} http://download.proxmox.com/debian/pve trixie/pve-no-subscription amd64 {packages[i]} amd64 1.0 [1 234 kB]\r\n", ct);
            await SendAsync("\r0% [Working]\r42% [Connecting to download.proxmox.com]\r" + Lines("Fetched 112 MB in 4s (28.0 MB/s)",
                "(Reading database ... 74213 files and directories currently installed.)"), ct);
            foreach (var package in packages)
                await SendAsync(Lines($"Preparing to unpack .../{package}.deb ...", $"Unpacking {package} ...", $"Setting up {package} ..."), ct);

            if (state.Options.UpgradeConffilePrompt)
            {
                await SendAsync(Lines("", "Configuration file '/etc/issue'", " ==> Modified (by you or by a script) since installation.",
                    " ==> Package distributor has shipped an updated version.", "   What would you like to do about it ?  Your options are:",
                    "    Y or I  : install the package maintainer's version", "    N or O  : keep your currently-installed version",
                    "      D     : show the differences between the versions", "      Z     : start a shell to examine the situation",
                    " The default action is to keep your current version.") + "*** issue (Y/I/N/O/D/Z) [default=N] ? ", ct);
                // Nobody answers in place of the administrator: the session stays open until the client closes it.
                while (await ReceiveAsync(ct) is not null)
                {
                }

                return;
            }

            var kernel = packages.Any(p => p.StartsWith("proxmox-kernel", StringComparison.Ordinal));
            state.CompleteUpgrade(node, kernel);
            await SendAsync(Lines("Processing triggers for man-db ...", "Processing triggers for pve-ha-manager ..."), ct);
            if (kernel)
                await SendAsync(Lines("", "Seems you installed a kernel update - Please consider rebooting", "this node to activate the new kernel."), ct);
            await FinishAsync(ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Client parti.
        }
    }

    /// <summary>End of pveupgrade: a shell, left with "exit".</summary>
    private async Task FinishAsync(CancellationToken ct)
    {
        await SendAsync(Lines("", "starting shell") + $"\u001b]0;root@{node}: ~\u0007root@{node}:~# ", ct);
        while (await ReceiveInputAsync(ct) is { } input)
        {
            if (input.Trim() == "exit")
            {
                await SendAsync("exit\r\nlogout\r\n", ct);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                return;
            }
        }
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\r\n"));

    private Task SendAsync(string text, CancellationToken ct) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Binary, true, ct);

    /// <summary>Next input ("0:length:data"); resizes ("1:…") and keep-alives ("2") ignored.</summary>
    private async Task<string?> ReceiveInputAsync(CancellationToken ct)
    {
        while (await ReceiveAsync(ct) is { } message)
        {
            if (!message.StartsWith("0:", StringComparison.Ordinal))
                continue;
            var colon = message.IndexOf(':', 2);
            return colon < 0 ? "" : message[(colon + 1)..];
        }

        return null;
    }

    private async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var result = await socket.ReceiveAsync(_Buffer, ct);
        return result.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(_Buffer, 0, result.Count);
    }
}
