using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Leftovers of a half-removed monitor or manager and what the SSH key reads of them: GET
///     /nodes/{node}/ceph/cfg/raw (ceph.conf), "ceph-layout" (/var/lib/ceph folders and running services, read-only),
///     "ceph-dir-clean" (folder of a monitor or manager that is not running, set aside) and "ceph-conf-write" (ceph.conf received on
///     standard input, old one kept). A monitor left by <see cref="LeaveStaleMonitor" /> is no longer in the monmap but ceph.conf keeps
///     its section and address: <c>POST ceph/mon</c> answers "monitor address '…' already in use" (and "monitor directory '…' already
///     exists" if its folder remained). A manager left by <see cref="LeaveStaleManager" /> keeps its folder: POST ceph/mgr answers
///     "ceph manager directory '…' already exists".
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Monitors removed from the monmap whose [mon.X] section and address ceph.conf keeps: name → address.</summary>
    private readonly Dictionary<string, string> _ConfStale = new(StringComparer.Ordinal);

    private readonly HashSet<string> _ConfStaleHosts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _StaleMonDirs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _StaleMgrDirs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _StaleMgrRunning = new(StringComparer.Ordinal);
    private readonly HashSet<string> _MonsStopped = new(StringComparer.Ordinal);
    private readonly List<string> _CephConfWrites = [];
    private readonly List<string> _CephAside = [];

    /// <summary>ceph.conf texts received by "ceph-conf-write", in order (the old one is kept on the node).</summary>
    public IReadOnlyList<string> CephConfWrites
    {
        get
        {
            lock (_Lock)
                return [.. _CephConfWrites];
        }
    }

    /// <summary>Folders set aside by "ceph-dir-clean", in order ("node/mon.name").</summary>
    public IReadOnlyList<string> CephDirsSetAside
    {
        get
        {
            lock (_Lock)
                return [.. _CephAside];
        }
    }

    /// <summary>IP address of a node (that of its monitor in ceph.conf).</summary>
    public string NodeAddress(string node)
    {
        lock (_Lock)
            return _Nodes.First(n => n.Name == node).Ip;
    }

    /// <summary>ceph.conf as read by GET /nodes/{node}/ceph/cfg/raw: monitors of the monmap, plus the leftovers.</summary>
    public string CephConf()
    {
        lock (_Lock)
        {
            var monitors = CephMonNodes();
            var hosts = monitors.Select(n => n.Ip).Concat(_ConfStale.Values).Concat(_ConfStaleHosts).Distinct(StringComparer.Ordinal);
            var text = new StringBuilder();
            text.Append("[global]\n\tauth_client_required = cephx\n\tauth_cluster_required = cephx\n\tauth_service_required = cephx\n");
            text.Append("\tfsid = ").Append(CephFsid).Append("\n\tmon_allow_pool_delete = true\n\tmon_host = ").Append(string.Join(' ', hosts)).Append('\n');
            text.Append("\tms_bind_ipv4 = true\n\tms_bind_ipv6 = false\n\tosd_pool_default_min_size = 2\n\tosd_pool_default_size = 3\n");
            text.Append("\tpublic_network = ").Append(_CephBuild.Network ?? "10.0.100.0/24").Append("\n\n[client]\n\tkeyring = /etc/pve/priv/$cluster.$name.keyring\n");
            foreach (var (name, ip) in monitors.Select(n => (n.Name, n.Ip)).Concat(_ConfStale.Select(s => (s.Key, s.Value))))
                text.Append("\n[mon.").Append(name).Append("]\n\tpublic_addr = ").Append(ip).Append('\n');
            return text.ToString();
        }
    }

    /// <summary>GET /nodes/{node}/ceph/cfg/raw : ceph.conf brut.</summary>
    internal string CephConfRaw(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCephPackages(node);
            EnsureCephInitialized();
        }

        return CephConf();
    }

    /// <summary>
    ///     The node's monitor is no longer in the monmap (removed by hand), but ceph.conf keeps its [mon.X] section and its address in
    ///     mon_host; with <paramref name="directory" />, its /var/lib/ceph/mon folder remained too.
    /// </summary>
    public void LeaveStaleMonitor(string node, bool directory = false)
    {
        lock (_Lock)
        {
            var ip = _Nodes.First(n => n.Name == node).Ip;
            if (ScenarioCeph)
                _CephRemovedMons.Add(node);
            else
                _CephBuild.Monitors.Remove(node);
            _CephMonsOut.Remove(node);
            _MonsStopped.Remove(node);
            _ConfStale[node] = ip;
            if (directory)
                _StaleMonDirs.Add(node);
        }
    }

    /// <summary>
    ///     The node's manager is no longer declared to Ceph, but its /var/lib/ceph/mgr folder remained; <paramref name="running" />: its
    ///     service is still running (Ceph has not registered it again yet), otherwise it is stopped.
    /// </summary>
    public void LeaveStaleManager(string node, bool running)
    {
        lock (_Lock)
        {
            if (ScenarioCeph)
                _CephRemovedMgrs.Add(node);
            else
                _CephBuild.Managers.Remove(node);
            _StaleMgrDirs.Add(node);
            if (running)
                _StaleMgrRunning.Add(node);
        }
    }

    /// <summary>The node's monitor, still in the monmap, is stopped (out of quorum, service inactive).</summary>
    public void StopCephMonitor(string node)
    {
        lock (_Lock)
        {
            _CephMonsOut.Add(node);
            _MonsStopped.Add(node);
        }
    }

    /// <summary>Leftovers of a monitor when creating it: its address first, then its folder (called under lock).</summary>
    private void EnsureNoMonitorLeftovers(string node, string monId)
    {
        var ip = _Nodes.First(n => n.Name == node).Ip;
        if (_ConfStale.ContainsKey(node) || _ConfStaleHosts.Contains(ip))
            throw new FakePveException(500, $"monitor address '{ip}' already in use");
        if (_StaleMonDirs.Contains(node))
            throw new FakePveException(500, $"monitor directory '/var/lib/ceph/mon/ceph-{monId}' already exists");
    }

    /// <summary>"ceph-layout", "ceph-dir-clean" and "ceph-conf-write", or null if it is none of these commands.</summary>
    internal FakeShellAnswer? CephCoherenceSsh(string node, string? command, string? input)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("ceph-layout" or "ceph-dir-clean" or "ceph-conf-write"))
            return null;
        var wantsArgument = parts[0] == "ceph-dir-clean";
        if (parts.Length != (wantsArgument ? 2 : 1) || Shell(node).Version < 30 || (wantsArgument && !AsideNameRegex().IsMatch(parts[1])))
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            switch (parts[0])
            {
                case "ceph-layout":
                    return new FakeShellAnswer(0, [.. LayoutLines(node), "layout-end"]);
                case "ceph-dir-clean":
                {
                    var service = parts[1];
                    var name = service[4..];
                    var mon = service.StartsWith("mon.", StringComparison.Ordinal);
                    var exists = mon ? CephMonNodes().Any(n => n.Name == name) || _StaleMonDirs.Contains(name) : CephMgrNodes().Any(n => n.Name == name) || _StaleMgrDirs.Contains(name);
                    if (!exists)
                        return new FakeShellAnswer(0, [$"absent={service}"]);
                    var running = mon ? CephMonNodes().Any(n => n.Name == name) && !_MonsStopped.Contains(name) : CephMgrNodes().Any(n => n.Name == name) || _StaleMgrRunning.Contains(name);
                    if (running)
                        return new FakeShellAnswer(3, []) { Errors = [$"{service} runs on {node}: nothing moved"] };
                    _CephAside.Add($"{node}/{service}");
                    (mon ? _StaleMonDirs : _StaleMgrDirs).Remove(name);
                    return new FakeShellAnswer(0, [$"aside={service}"]);
                }
                default:
                {
                    if (string.IsNullOrWhiteSpace(input) || input.Length > 65536 || !input.Contains("[global]", StringComparison.Ordinal))
                        return new FakeShellAnswer(3, []) { Errors = ["refused: not a ceph.conf"] };
                    _CephConfWrites.Add(input);
                    var sections = MonSection().Matches(input).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                    foreach (var name in _ConfStale.Keys.Where(k => !sections.Contains(k)).ToList())
                        _ConfStale.Remove(name);
                    foreach (var host in _ConfStaleHosts.Where(h => !input.Contains(h, StringComparison.Ordinal)).ToList())
                        _ConfStaleHosts.Remove(host);
                    return new FakeShellAnswer(0, [$"saved=/var/lib/ceph/wilco-ceph.conf.{_CephConfWrites.Count}", "written=/etc/pve/ceph.conf"]);
                }
            }
        }
    }

    private IEnumerable<string> LayoutLines(string node)
    {
        var mon = CephMonNodes().Any(n => n.Name == node);
        if (mon || _StaleMonDirs.Contains(node))
            yield return $"dir=mon.{node}";
        if (mon && !_MonsStopped.Contains(node))
            yield return $"active=mon.{node}";
        var mgr = CephMgrNodes().Any(n => n.Name == node);
        if (mgr || _StaleMgrDirs.Contains(node))
            yield return $"dir=mgr.{node}";
        if (mgr || _StaleMgrRunning.Contains(node))
            yield return $"active=mgr.{node}";
        foreach (var osd in CephOsdDefs().Where(d => d.Node == node).OrderBy(d => d.Id))
        {
            yield return $"dir=osd.{osd.Id}";
            if (!osd.Stopped)
                yield return $"active=osd.{osd.Id}";
        }
    }

    /// <summary>"ceph-unblock" of a monitor or manager: the service starts again (called under lock).</summary>
    private void CephCoherenceRestarted(string service)
    {
        var name = service[4..];
        if (service.StartsWith("mon.", StringComparison.Ordinal))
            _MonsStopped.Remove(name);
        else if (service.StartsWith("mgr.", StringComparison.Ordinal) && _StaleMgrDirs.Remove(name))
        {
            _StaleMgrRunning.Remove(name);
            if (ScenarioCeph)
                _CephRemovedMgrs.Remove(name);
            else if (!_CephBuild.Managers.Contains(name))
                _CephBuild.Managers.Add(name);
        }
    }

    [GeneratedRegex(@"^(mon|mgr)\.[A-Za-z0-9][A-Za-z0-9.-]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AsideNameRegex();

    [GeneratedRegex(@"^\[mon\.([^\]]+)\]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MonSection();
}

/// <summary>ceph.conf route of the fake Proxmox (FakePveState.CephCoherence).</summary>
internal static class FakePveCephCoherenceApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state) =>
        api.MapGet("/nodes/{node}/ceph/cfg/raw", (string node) => FakePveApp.Data(state.CephConfRaw(node)));
}
