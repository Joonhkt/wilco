namespace Wilco.FakePve;

/// <summary>
///     Verbs of the Health actions: each answers like the script ("restarted=", "cleared=", "grown="…),
///     "sys-usage" returns plausible sizes in KB, "pbs-probe" reaches the PBS and returns a fixed fingerprint. Nothing is changed in the state
///     of the fake cluster: these actions only touch the host. Received commands are kept for the tests.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly HashSet<string> _HealthVerbs = new(StringComparer.Ordinal)
    {
        "corosync-restart", "qdevice-restart", "qdevice-install", "qdevice-setup", "zpool-offline", "zpool-replace", "zpool-clear", "zpool-scrub",
        "lvthin-meta", "smart-test", "pbs-probe", "replicate-snap-del", "sys-clean", "sys-usage", "root-pubkey", "qdevice-uninstall", "qnetd-install",
        "qnetd-remove"
    };

    private static readonly HashSet<string> _HealthVerbsWithoutArgument = new(StringComparer.Ordinal)
    {
        "corosync-restart", "qdevice-restart", "qdevice-install", "sys-usage", "root-pubkey", "qdevice-uninstall"
    };

    /// <summary>Host of the QDevice set by "qdevice-setup": /cluster/config/qdevice then returns it as a joined QDevice.</summary>
    private string? _QDeviceSet;

    /// <summary>"pvecm qdevice setup" writes the device in the cluster configuration, then fails on the second node.</summary>
    internal bool QDeviceSetupFailsOnceWritten { get; set; }

    /// <summary>"pvecm qdevice setup" lasts until this is set (tests: another cluster on the same third host meanwhile).</summary>
    internal ManualResetEventSlim? QDeviceSetupHold { get; set; }

    /// <summary>Node keys authorized for root by "qnetd-install" (simulated third host), removed by "qnetd-remove".</summary>
    private readonly HashSet<string> _QnetdKeys = new(StringComparer.Ordinal);

    /// <summary>Node keys still authorized for root on the simulated third host, for the tests.</summary>
    public int QnetdKeys
    {
        get
        {
            lock (_QnetdKeys)
                return _QnetdKeys.Count;
        }
    }

    private readonly List<string> _HealthCommands = [];

    /// <summary>Commands of the Health actions received ("verb argument"), for the tests.</summary>
    public IReadOnlyList<string> HealthCommands
    {
        get
        {
            lock (_HealthCommands)
                return [.. _HealthCommands];
        }
    }

    internal FakeShellAnswer? HealthGesturesSsh(string node, string? command)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (!_HealthVerbs.Contains(parts[0]))
            return null;
        if (parts.Length != (_HealthVerbsWithoutArgument.Contains(parts[0]) ? 1 : 2) || Shell(node).Version < 49)
            return Refused(command);
        lock (_HealthCommands)
            _HealthCommands.Add(command);
        var argument = parts.Length > 1 ? parts[1] : "";
        return parts[0] switch
        {
            "corosync-restart" => new FakeShellAnswer(0, ["restarted=corosync"]),
            "qdevice-restart" => new FakeShellAnswer(0, ["restarted=corosync-qdevice"]),
            "qdevice-install" => new FakeShellAnswer(0, ["qdevice=installed"]),
            "qdevice-setup" => QDeviceSetup(argument),
            "root-pubkey" => new FakeShellAnswer(0, [$"pubkey=ssh-rsa {Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("fake-root-key-of-" + node + "-0123456789"))} root@{node}"]),
            "qdevice-uninstall" => new FakeShellAnswer(0, ["qdevice=removed"]),
            "qnetd-install" => QnetdInstall(argument),
            "qnetd-remove" => QnetdRemove(argument),
            "zpool-offline" => new FakeShellAnswer(0, [$"offline={argument.Split(',')[^1]}"]),
            "zpool-replace" => new FakeShellAnswer(0, [$"replacing={argument.Split(',')[^1]}"]),
            "zpool-clear" => new FakeShellAnswer(0, [$"cleared={argument}"]),
            "zpool-scrub" => new FakeShellAnswer(0, [$"scrub={argument}"]),
            "lvthin-meta" => new FakeShellAnswer(0, [$"grown={argument.Split(',')[^1]}"]),
            "smart-test" => new FakeShellAnswer(0, ["started=smart"]),
            "pbs-probe" => new FakeShellAnswer(0, ["reach=1", "port=1", "fingerprint=AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99"]),
            "replicate-snap-del" => new FakeShellAnswer(0, [$"destroyed={argument}"]),
            "sys-usage" => new FakeShellAnswer(0, ["journal=1843200", "apt=524288", "free=2097152", "vz=41943040", "iso=12582912", "dump=20971520"]),
            _ => SysClean(node)
        };
    }

    /// <summary>Nodes that went through "sys-clean": their monitor is no longer low (FAKEPVE_CEPH_MON_DISK_LOW).</summary>
    private readonly HashSet<string> _SysCleaned = new(StringComparer.Ordinal);

    private FakeShellAnswer SysClean(string node)
    {
        lock (_SysCleaned)
            _SysCleaned.Add(node);
        return new FakeShellAnswer(0, ["freed=1572864"]);
    }

    /// <summary>Reads left where Ceph still returns MON_DISK_LOW after the cleanup (FAKEPVE_CEPH_MON_DISK_LAG), initialized on the first read.</summary>
    private int? _MonDiskLag;

    private bool TakeMonDiskLag()
    {
        lock (_SysCleaned)
        {
            _MonDiskLag ??= Options.CephMonDiskLag;
            if (_MonDiskLag <= 0)
                return false;
            _MonDiskLag--;
            return true;
        }
    }

    private bool SysCleaned(string node)
    {
        lock (_SysCleaned)
            return _SysCleaned.Contains(node);
    }

    private FakeShellAnswer QDeviceSetup(string address)
    {
        QDeviceSetupHold?.Wait(TimeSpan.FromSeconds(30));
        lock (_Lock)
            _QDeviceSet = address;
        if (QDeviceSetupFailsOnceWritten)
            return new FakeShellAnswer(1, ["starting corosync-qdevice on the second node failed"]);
        return new FakeShellAnswer(0, [$"qdevice={address}"]);
    }

    private FakeShellAnswer QnetdInstall(string argument)
    {
        lock (_QnetdKeys)
            foreach (var key in argument.Split(','))
                _QnetdKeys.Add(key);
        return new FakeShellAnswer(0, ["qnetd=installed", "keys=added"]);
    }

    private FakeShellAnswer QnetdRemove(string argument)
    {
        if (argument is not ("keys" or "purge"))
            return new FakeShellAnswer(2, [$"commande refusée : qnetd-remove {argument}"]);
        lock (_QnetdKeys)
            _QnetdKeys.Clear();
        return new FakeShellAnswer(0, [argument == "purge" ? "qnetd=removed" : "keys=removed"]);
    }
}
