namespace Wilco.FakePve;

/// <summary>
///     Aligning Ceph versions (SSH key script): "ceph-upgrade" updates the node's Ceph packages without touching the
///     services; the node only runs 19.2.3 once its monitor, its manager and all its OSDs have been restarted after that update
///     (POST /ceph/restart). The restarts are kept in order for the tests (<see cref="CephRestarts" />).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Nodes whose Ceph packages have been updated by "ceph-upgrade".</summary>
    private readonly HashSet<string> _CephUpgraded = new(StringComparer.Ordinal);

    /// <summary>Services restarted since the package update of their node ("mon.pve1", "osd.3").</summary>
    private readonly Dictionary<string, HashSet<string>> _CephRestartedAfterUpgrade = new(StringComparer.Ordinal);

    /// <summary>Completed Ceph service restarts, in order ("node/service"), for the tests.</summary>
    private readonly List<string> _CephRestarts = [];

    /// <summary>Completed Ceph service restarts, in order ("node/service").</summary>
    public IReadOnlyList<string> CephRestarts
    {
        get
        {
            lock (_Lock)
                return [.. _CephRestarts];
        }
    }

    /// <summary>Ceph package updates done by "ceph-upgrade", in order (nodes).</summary>
    public IReadOnlyList<string> CephUpgrades
    {
        get
        {
            lock (_Lock)
                return [.. _CephUpgradeLog];
        }
    }

    private readonly List<string> _CephUpgradeLog = [];

    /// <summary>"ceph-upgrade", or null if it is not this command; without Ceph on the node, code 3 like the script.</summary>
    internal FakeShellAnswer? CephUpgradeSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("ceph-upgrade", StringComparison.Ordinal))
            return null;
        if (command != "ceph-upgrade" || Shell(node).Version < 28)
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            var index = _Nodes.FindIndex(n => n.Name == node);
            if (!CephOsds().Any(o => o.NodeIndex == index))
                return new FakeShellAnswer(3, []) { Errors = [$"no ceph package installed on {node}"] };
            _CephUpgraded.Add(node);
            _CephRestartedAfterUpgrade.Remove(node);
            _CephUpgradeLog.Add(node);
        }

        return new FakeShellAnswer(0, ["Setting up ceph-common (19.2.3-pve1) ...", "Setting up ceph-osd (19.2.3-pve1) ..."]);
    }

    /// <summary>A Ceph service of the node has just been restarted (effect of the srvrestart task).</summary>
    private void CephRestarted(string node, string service)
    {
        _CephRestarts.Add($"{node}/{service}");
        if (_CephUpgraded.Contains(node))
        {
            if (!_CephRestartedAfterUpgrade.TryGetValue(node, out var done))
                _CephRestartedAfterUpgrade[node] = done = new HashSet<string>(StringComparer.Ordinal);
            done.Add(service);
        }
    }

    /// <summary>
    ///     Demo (Restart Ceph on a node): an active MDS on the first node (monitor, manager, OSDs and MDS: all the rows of
    ///     the window) and a standby MDS on the second.
    /// </summary>
    private void SeedShowcaseMds()
    {
        if (_Nodes.Count >= 2)
            AddMds(_Nodes[0].Name, _Nodes[1].Name);
    }

    /// <summary>Tests: an active MDS on <paramref name="active" />, a standby MDS on <paramref name="standby" /> (named after their node).</summary>
    public void SeedMds(string active, string standby)
    {
        lock (_Lock)
            AddMds(active, standby);
    }

    private void AddMds(string active, string standby)
    {
        _CephMds.Add(new FakeCephMds(active, active) { State = "up:active" });
        _CephMds.Add(new FakeCephMds(standby, standby) { State = "up:standby" });
    }

    /// <summary>The node runs 19.2.3: packages updated, then monitor, manager and OSDs restarted since.</summary>
    private bool CephNodeAligned(int nodeIndex)
    {
        var node = _Nodes[nodeIndex].Name;
        if (!_CephUpgraded.Contains(node) || !_CephRestartedAfterUpgrade.TryGetValue(node, out var done))
            return false;
        var required = new List<string> { $"mon.{node}", $"mgr.{node}" };
        required.AddRange(CephOsds().Where(o => o.NodeIndex == nodeIndex).Select(o => $"osd.{o.Id}"));
        return required.All(done.Contains);
    }
}
