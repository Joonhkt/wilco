using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Ceph boot and safe stop commands: "boot-facts", "kernel-purge", "dmi-memory", "vhost-facts", "ceph-ok-to-stop",
///     "ceph-mds-fail", "ct-features", "ceph-mon-compact", in the format of the real script. FAKEPVE_BOOT_SHORT nodes: six kernels, ESP almost full and an ESP
///     not tracked, healthy after "kernel-purge"; FAKEPVE_CEPH_BUSY daemons: Ceph refuses to stop them.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Surplus old kernels of a FAKEPVE_BOOT_SHORT node.</summary>
    private static readonly string[] _OldKernels = ["6.8.12-4-pve", "6.8.12-8-pve", "6.11.11-2-pve", "6.14.5-1-pve"];

    /// <summary>
    ///     Series packages (proxmox-kernel-X.Y) of the old series, as on a node upgraded series after series: they hold their kernels and
    ///     go away with them; the current series (6.14) keeps its own.
    /// </summary>
    private static readonly string[] _OldSeries = ["6.8", "6.11"];

    /// <summary>Second EFI partition of a FAKEPVE_BOOT_SHORT node, not tracked by proxmox-boot-tool.</summary>
    private static readonly string[] _UntrackedEsp = ["esp=/dev/nvme1n1p2 uuid=AAAA-0002 total=1046528 free=60000 mounted=- tracked=0"];

    /// <summary>First version of the script whose "boot-facts" reads the ARC and which knows "zfs-arc-max" (1.0.0-beta.2, NodeSshRules.ZfsArcSince).</summary>
    internal static readonly int ZfsArcSince = FakeScriptVersion.Of(1, 0, 0) - 1_000 + 2;

    private const long FakeGib = 1L << 30;

    /// <summary>ARC maximum set by "zfs-arc-max" on a FAKEPVE_ZFS_ARC node (bytes).</summary>
    private readonly Dictionary<string, long> _ArcMax = new(StringComparer.Ordinal);

    /// <summary>FAKEPVE_BOOT_SHORT nodes whose old kernels have been purged.</summary>
    private readonly HashSet<string> _KernelsPurged = new(StringComparer.Ordinal);

    internal FakeShellAnswer? BootCephSsh(string node, string? command)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("boot-facts" or "kernel-purge" or "dmi-memory" or "vhost-facts" or "ceph-ok-to-stop" or "ceph-mds-fail" or "ct-features" or "ceph-mon-compact"
            or "zfs-arc-max"))
            return null;
        if (parts[0] == "zfs-arc-max" && Shell(node).Version < ZfsArcSince)
            return Refused(command);
        if (Shell(node).Version < 72 || parts.Length > 2)
            return Refused(command);
        var argument = parts.Length == 2 ? parts[1] : "";
        return parts[0] switch
        {
            "boot-facts" when argument.Length == 0 => BootFacts(node),
            "kernel-purge" when argument.Length == 0 => KernelPurge(node),
            "dmi-memory" when argument.Length == 0 => DmiMemory(),
            "vhost-facts" when argument.Length == 0 => new FakeShellAnswer(0, ["max-mem-regions=64", "configured=0"]),
            "zfs-arc-max" => ZfsArcMax(node, command, argument),
            "ceph-ok-to-stop" => CephOkToStop(node, command, argument),
            "ceph-mds-fail" => CephMdsFail(node, command, argument),
            "ct-features" => CtFeatures(node, command, argument),
            "ceph-mon-compact" when FakeDaemonNameRegex().IsMatch(argument) => CephInstalled(node)
                ? new FakeShellAnswer(0, ["mon-store-before=1048576", "mon-store-after=524288", "ceph-mon-compact-end"])
                : new FakeShellAnswer(3, []) { Errors = [$"no ceph on {node}"] },
            _ => Refused(command)
        };
    }

    private bool BootShort(string node)
    {
        lock (_Lock)
            return Options.BootShortNodes.Contains(node, StringComparer.Ordinal) && !_KernelsPurged.Contains(node);
    }

    private FakeShellAnswer BootFacts(string node)
    {
        var shortNode = BootShort(node);
        var old = shortNode ? _OldKernels : [];
        return new FakeShellAnswer(0,
        [
            "running=6.14.8-2-pve", "efi=1", "boot-free=40000000", "boot-total=60000000", "boot-own=0",
            .. old.Select(v => $"kernel=proxmox-kernel-{v}-signed"), "kernel=proxmox-kernel-6.14.8-1-pve-signed", "kernel=proxmox-kernel-6.14.8-2-pve-signed",
            "kernel-size=95000", "pbt=1",
            $"esp=/dev/nvme0n1p2 uuid=AAAA-0001 total=1046528 free={(shortNode ? 60000 : 700000)} mounted=- tracked=1",
            .. shortNode ? _UntrackedEsp : [],
            "efibootmgr-begin", "BootCurrent: 0001", "BootOrder: 0001,0000", "Boot0000* UEFI OS", "Boot0001* Linux Boot Manager", "efibootmgr-end",
            .. ZfsArcFacts(node),
            "boot-facts-end"
        ]);
    }

    private FakeShellAnswer KernelPurge(string node)
    {
        if (!BootShort(node))
            return new FakeShellAnswer(0, ["purged=0", "kernels-left=2", "boot-free=40000000"]);
        lock (_Lock)
            _KernelsPurged.Add(node);
        return new FakeShellAnswer(0,
        [
            .. _OldKernels.Select(v => $"removed=proxmox-kernel-{v}-signed"), "removed=proxmox-kernel-6.14.8-1-pve-signed",
            .. _OldSeries.Select(s => $"removed=proxmox-kernel-{s}"), "purged=5", "kernels-left=2", "boot-free=40400000"
        ]);
    }

    /// <summary>Output of dmidecode -t memory filtered by the script: 16 slots, 8 32 GB DDR4 modules.</summary>
    private static FakeShellAnswer DmiMemory()
    {
        var lines = new List<string> { "dmi-begin", "Physical Memory Array", "\tNumber Of Devices: 16" };
        for (var i = 0; i < 16; i++)
        {
            var installed = i < 8;
            var slot = $"DIMM_{(installed ? 'A' : 'B')}{(i % 8 + 1).ToString(CultureInfo.InvariantCulture)}";
            lines.Add("Memory Device");
            lines.Add(installed ? "\tSize: 32 GB" : "\tSize: No Module Installed");
            lines.Add("\tForm Factor: DIMM");
            lines.Add($"\tLocator: {slot}");
            lines.Add($"\tBank Locator: P0_Node0_Channel{(i % 8).ToString(CultureInfo.InvariantCulture)}_Dimm{(installed ? 0 : 1)}");
            lines.Add(installed ? "\tType: DDR4" : "\tType: Unknown");
            lines.Add(installed ? "\tSpeed: 3200 MT/s" : "\tSpeed: Unknown");
            lines.Add(installed ? "\tConfigured Memory Speed: 2933 MT/s" : "\tConfigured Memory Speed: Unknown");
        }

        lines.Add("dmi-end");
        return new FakeShellAnswer(0, lines);
    }

    private FakeShellAnswer CephOkToStop(string node, string command, string argument)
    {
        var kind = argument.Split(':')[0];
        var ids = argument.Length > kind.Length ? argument[(kind.Length + 1)..] : "";
        var valid = kind switch
        {
            "osd" => FakeOsdIdsRegex().IsMatch(ids),
            "mon" or "mds" => FakeDaemonNamesRegex().IsMatch(ids),
            _ => false
        };
        if (!valid)
            return Refused(command);
        if (!CephInstalled(node))
            return new FakeShellAnswer(3, []) { Errors = [$"no ceph on {node}"] };
        Interlocked.Increment(ref CephOkToStopCalls);
        var busy = ids.Split(',').Any(id => Options.CephNotOkToStop.Concat(CephBusyNow).Contains($"{kind}.{id}", StringComparer.Ordinal));
        return new FakeShellAnswer(0, busy
            ? [$"kind={kind}", "ok-to-stop=0", "detail=Error EBUSY: unsafe to stop osd(s) at this time (2 PGs are or would become offline)"]
            : [$"kind={kind}", "ok-to-stop=1"]);
    }

    private FakeShellAnswer CephMdsFail(string node, string command, string name)
    {
        if (!FakeDaemonNameRegex().IsMatch(name))
            return Refused(command);
        if (!CephInstalled(node))
            return new FakeShellAnswer(3, []) { Errors = [$"no ceph on {node}"] };
        lock (_Lock)
        {
            var mds = _CephMds.FirstOrDefault(m => m.Name == name);
            var standby = _CephMds.FirstOrDefault(m => m != mds && m.State == "up:standby");
            if (mds is null || standby is null)
                return new FakeShellAnswer(3, []) { Errors = [$"refused: no standby MDS can take over {name}"] };
            (mds.State, standby.State) = (standby.State, mds.State);
        }

        return new FakeShellAnswer(0, [$"failed={name}"]);
    }

    private FakeShellAnswer CtFeatures(string node, string command, string argument)
    {
        var colon = argument.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || !FakeCtIdRegex().IsMatch(argument[..colon]))
            return Refused(command);
        var vmId = int.Parse(argument[..colon], CultureInfo.InvariantCulture);
        var line = argument[(colon + 1)..];
        var mount = false;
        if (line != "_")
        {
            var parts = line.Split(',');
            if (parts.Length is < 1 or > 6 || parts.Any(p => !FakeCtFeatureRegex().IsMatch(p))
                                         || parts.Select(p => p.Split('=')[0]).Distinct(StringComparer.Ordinal).Count() != parts.Length)
                return Refused(command);
            mount = parts.Any(p => p.StartsWith("mount=", StringComparison.Ordinal));
        }

        lock (_Lock)
        {
            var ct = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Type == "lxc" && g.Node == node);
            if (ct is null)
                return new FakeShellAnswer(3, []) { Errors = [$"no container {vmId} on {node}"] };
            if (mount && ct.Config.GetValueOrDefault("unprivileged") == "1")
                return new FakeShellAnswer(3, []) { Errors = ["refused: mount needs a privileged container"] };
            if (line == "_")
                ct.Config.Remove("features");
            else
                ct.Config["features"] = line;
        }

        return new FakeShellAnswer(0, [$"features={line}"]);
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,4})(,(0|[1-9][0-9]{0,4})){0,255}\z")]
    private static partial Regex FakeOsdIdsRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}(,[A-Za-z0-9][A-Za-z0-9.-]{0,62}){0,15}\z")]
    private static partial Regex FakeDaemonNamesRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,62}\z")]
    private static partial Regex FakeDaemonNameRegex();

    [GeneratedRegex(@"^[1-9][0-9]{2,8}\z")]
    private static partial Regex FakeCtIdRegex();

    [GeneratedRegex(@"^((nesting|keyctl|fuse|mknod|force_rw_sys)=[01]|mount=(nfs|cifs)(;(nfs|cifs))?)\z")]
    private static partial Regex FakeCtFeatureRegex();

    /// <summary>ARC lines of "boot-facts": only from the script version that reads them; "zfs=0" outside FAKEPVE_ZFS_ARC.</summary>
    private IEnumerable<string> ZfsArcFacts(string node)
    {
        if (Shell(node).Version < ZfsArcSince)
            return [];
        if (!Options.ZfsArcNodes.Contains(node, StringComparer.Ordinal))
            return ["zfs=0"];
        var (size, max) = ArcOf(node);
        return
        [
            "zfs=1", $"arc-size={size}", $"arc-c-max={max}", $"arc-c-min={2 * FakeGib}", $"arc-param-max={(max == 32 * FakeGib ? 0 : max)}", "arc-param-min=0",
            $"mem-total-kb={64 * FakeGib / 1024}", "root-fs=zfs", $"zpool-size={4L << 40}"
        ];
    }

    private (long Size, long Max) ArcOf(string node)
    {
        lock (_Lock)
        {
            var max = _ArcMax.GetValueOrDefault(node, 32 * FakeGib);
            return (Math.Min(30 * FakeGib, max), max);
        }
    }

    /// <summary>"zfs-arc-max octets" like the script: form checked, zfs module, below the RAM, above c_min; then kept.</summary>
    private FakeShellAnswer ZfsArcMax(string node, string command, string argument)
    {
        if (!FakeArcBytesRegex().IsMatch(argument) || !long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
            return Refused(command);
        if (!Options.ZfsArcNodes.Contains(node, StringComparer.Ordinal))
            return new FakeShellAnswer(3, []) { Errors = [$"no zfs module on {node}"] };
        if (bytes >= 64 * FakeGib)
            return new FakeShellAnswer(3, []) { Errors = [$"refused: {bytes} bytes is not below the memory of {node}"] };
        if (bytes <= 2 * FakeGib)
            return new FakeShellAnswer(3, []) { Errors = [$"refused: zfs_arc_max must be above the arc minimum ({2 * FakeGib} bytes) on {node}"] };
        lock (_Lock)
            _ArcMax[node] = bytes;
        var (size, _) = ArcOf(node);
        return new FakeShellAnswer(0, ["update-initramfs: Generating /boot/initrd.img-6.14.8-2-pve", $"arc-max={bytes}", "persisted=/etc/modprobe.d/zfs.conf",
            "initramfs=updated", $"arc-size={size}"]);
    }

    [GeneratedRegex(@"^[1-9][0-9]{8,13}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FakeArcBytesRegex();
}
