namespace Wilco.FakePve;

/// <summary>
///     "Make room" (Ceph): "ceph-space" (RBD trash of ceph-vm and ceph-bulk, monitor database of the node, disk of the
///     monitors, journal, balancer), "ceph-trash-purge pool" (trash emptied), "ceph-balancer-upmap" (balancer in upmap mode, active), in the
///     format of the real script. Ceph absent from the node: code 3, like the script.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Images in the RBD trash of each RBD pool.</summary>
    private readonly Dictionary<string, int> _CephTrash = new(StringComparer.Ordinal) { ["ceph-vm"] = 3, ["ceph-bulk"] = 0 };

    /// <summary>Balancer mode and whether it is running.</summary>
    private (string Mode, bool Active) _CephBalancer = ("none", false);

    /// <summary>Images in the RBD trash of a pool, for the tests.</summary>
    public int CephTrash(string pool)
    {
        lock (_Lock)
            return _CephTrash.GetValueOrDefault(pool);
    }

    /// <summary>Balancer (mode, active), for the tests.</summary>
    public (string Mode, bool Active) CephBalancer
    {
        get
        {
            lock (_Lock)
                return _CephBalancer;
        }
    }

    internal FakeShellAnswer? CephCleanupSsh(string node, string? command)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("ceph-space" or "ceph-trash-purge" or "ceph-balancer-upmap"))
            return null;
        if (Shell(node).Version < FakeScriptVersion.Of(0, 0, 0))
            return Refused(command);
        if (!CephInstalled(node))
            return new FakeShellAnswer(3, []) { Errors = [$"no ceph on {node}"] };
        lock (_Lock)
        {
            switch (parts)
            {
                case ["ceph-space"]:
                    List<string> lines = ["ceph-space-begin", $"mon-store={node}:18874368", "mon-disk=78", "journal=1843200",
                        $"balancer={_CephBalancer.Mode}:{(_CephBalancer.Active ? 1 : 0)}"];
                    lines.AddRange(_CephTrash.Select(t => $"trash={t.Key}:{t.Value}"));
                    lines.Add("ceph-space-end");
                    return new FakeShellAnswer(0, lines);
                case ["ceph-trash-purge", var pool] when _CephTrash.TryGetValue(pool, out var before):
                    _CephTrash[pool] = 0;
                    return new FakeShellAnswer(0, [$"trash-before={before}", "trash-after=0"]);
                case ["ceph-trash-purge", var pool]:
                    return new FakeShellAnswer(1, []) { Errors = [$"cannot purge trash of {pool} on {node}: rbd: error opening pool '{pool}': (2) No such file or directory"] };
                case ["ceph-balancer-upmap"]:
                    _CephBalancer = ("upmap", true);
                    return new FakeShellAnswer(0, ["balancer=upmap:1"]);
                default:
                    return Refused(command);
            }
        }
    }
}
