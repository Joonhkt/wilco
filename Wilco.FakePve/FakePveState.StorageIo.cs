using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Live non-Ceph storage (SSH key script): "disk-io &lt;secondes&gt;" returns, in the real format of zpool iostat -Hp -l
///     and iostat -dxN, a ZFS pool (rpool) and disks whose throughput undulates in the lively demo. One node in seven has no sysstat ("iostat-absent"; the script installs it on "check"),
///     one in two has no ZFS ("zpool-absent"), like real nodes.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Node without sysstat in the demo (seeded by its name).</summary>
    public static bool IostatMissingOn(string node) => Seed(node) % 7 == 3;

    /// <summary>
    ///     Tests: installing the script dependencies (sysstat) fails on this node for this reason (apt refuses); null: it succeeds again.
    ///     Played at the next "check" or "self-update" of this node.
    /// </summary>
    public void FailSshDependencies(string node, string? reason) => Shell(node).DepsFailure = reason;

    /// <summary>Tests: the script installed sysstat on this node (which did not have it) at the "check" that followed its deployment or replacement.</summary>
    public bool SysstatInstalledOn(string node) => Shell(node).SysstatInstalled;

    /// <summary>Node without ZFS in the demo.</summary>
    public static bool ZfsMissingOn(string node) => Seed(node) % 2 == 1;

    private static int Seed(string node) => node.Sum(c => c);

    /// <summary>"disk-io &lt;secondes&gt;", or null if it is not this command.</summary>
    internal FakeShellAnswer? DiskIoSsh(string node, string? command)
    {
        if (command is null || !(command == "disk-io" || command.StartsWith("disk-io ", StringComparison.Ordinal)))
            return null;
        if (Shell(node).Version < 28 || command.Split(' ') is not [_, var seconds] || !int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 10)
            return Refused(command);

        var seed = Seed(node);
        var lines = new List<string>();
        var shell = Shell(node);
        if (IostatMissingOn(node) && !shell.SysstatInstalled)
        {
            lines.Add("iostat-absent");
            // The script tried to install sysstat and did not manage it: its reason follows.
            if (shell.Version >= 31 && shell.DepsTried && shell.DepsFailure is { } reason)
                lines.Add($"iostat-failed: sysstat: {reason}");
        }
        else
        {
            lines.Add("iostat-begin");
            lines.Add($"Linux 6.14.11-2-pve ({node}) \t10/23/2026 \t_x86_64_\t(16 CPU)");
            lines.Add("");
            lines.Add("Device            r/s     rkB/s   rrqm/s  %rrqm r_await rareq-sz     w/s     wkB/s   wrqm/s  %wrqm w_await wareq-sz     d/s     dkB/s   drqm/s  %drqm d_await dareq-sz     f/s f_await  aqu-sz  %util");
            // A few devices that the application discards (loop, volume of a VM) among those it keeps.
            string[] devices = ["loop0", "nvme0n1", "pve-data", "pve-vm--100--disk--0", "sda", "sdb"];
            for (var i = 0; i < devices.Length; i++)
                lines.Add(Disk(devices[i], seed, i));
            lines.Add("");
            lines.Add("iostat-end");
        }

        if (ZfsMissingOn(node))
        {
            lines.Add("zpool-absent");
        }
        else
        {
            lines.Add("zpool-begin");
            var ops = (long)(40 + 400 * Wobble(seed + 11, 12));
            var writes = (long)(20 + 300 * Wobble(seed + 12, 14));
            var wait = (long)(300_000 + 4_000_000 * Wobble(seed + 13, 16));
            lines.Add(string.Join('\t', "rpool", "52428800000", "447000000000", ops.ToString(CultureInfo.InvariantCulture), writes.ToString(CultureInfo.InvariantCulture),
                (ops * 8192).ToString(CultureInfo.InvariantCulture), (writes * 16384).ToString(CultureInfo.InvariantCulture), wait.ToString(CultureInfo.InvariantCulture),
                (wait * 2).ToString(CultureInfo.InvariantCulture), (wait / 2).ToString(CultureInfo.InvariantCulture), wait.ToString(CultureInfo.InvariantCulture), "-", "-", "-", "-", "-", "-"));
            lines.Add("zpool-end");
        }

        return new FakeShellAnswer(0, lines);
    }

    /// <summary>iostat -dx line (sysstat 12): undulating reads, writes and waits, specific to the device.</summary>
    private static string Disk(string device, int seed, int index)
    {
        var read = 5 + 120 * Wobble(seed + index * 3, 11);
        var write = 3 + 200 * Wobble(seed + index * 3 + 1, 13);
        var rWait = 0.2 + 3 * Wobble(seed + index * 3 + 2, 17);
        var wWait = 0.4 + 6 * Wobble(seed + index * 3 + 2, 19);
        var util = Math.Min(100, (read + write) / 4);
        string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        return new StringBuilder().Append(device.PadRight(14)).Append(' ')
            .AppendJoin(' ', F(read), F(read * 12), "0.00", "0.00", F(rWait), "12.00", F(write), F(write * 18), "0.00", "0.00", F(wWait), "18.00", "0.00", "0.00", "0.00", "0.00", "0.00", "0.00",
                "0.00", "0.00", F((read + write) / 900), F(util)).ToString();
    }
}
