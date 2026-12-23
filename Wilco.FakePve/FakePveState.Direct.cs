namespace Wilco.FakePve;

/// <summary>
///     Live: cumulative counters of /cluster/resources (netin, netout, diskread, diskwrite in bytes since startup, like
///     Proxmox) for each running VM; lively demo (FAKEPVE_DEMO=1): CPU and RAM of the VMs, IO wait of the nodes and Ceph rates that
///     move by a few percent from one reading to the next, for lively curves. Outside the demo, the values stay fixed (tests).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>CPU of a running VM, as /cluster/resources gives it at this instant.</summary>
    private double LiveCpu(FakeGuest g) =>
        !Options.LiveDemo ? CpuOf(g) : Math.Round(Math.Clamp(CpuOf(g) * (0.7 + 0.6 * Wobble(g.VmId, 25)), 0.002, 1), 4);

    /// <summary>RAM used by a running VM, within ±4% in the lively demo.</summary>
    private long LiveMem(FakeGuest g) => !Options.LiveDemo ? g.Mem : Math.Min(g.MaxMem, (long)(g.Mem * (0.96 + 0.08 * Wobble(g.VmId + 7, 40))));

    /// <summary>IO wait of a node, undulating in the lively demo.</summary>
    private double LiveIoWait(int index, double wait) => !Options.LiveDemo ? wait : Math.Round(wait * (0.6 + 0.8 * Wobble(index + 31, 20)), 4);

    /// <summary>Ceph throughput or IOPS, undulating in the lively demo.</summary>
    private long LiveCeph(long value, int seed) => !Options.LiveDemo ? value : (long)(value * (0.5 + Wobble(seed, 15)));

    /// <summary>Cumulative counters of a running VM: their slope (the rate) undulates, without ever going backwards.</summary>
    private static void AddResourceCounters(FakeGuest g, Dictionary<string, object?> entry)
    {
        var seconds = Math.Max(1, (DateTimeOffset.UtcNow - g.StartedAt).TotalSeconds);

        long Counter(double rate, double phase)
        {
            const double w = 2 * Math.PI / 120;
            return (long)(rate * seconds + 0.5 * rate * (Math.Cos(phase) - Math.Cos(w * seconds + phase)) / w);
        }

        var net = 20_000 + g.VmId % 9 * 30_000;
        var disk = 150_000 + g.VmId % 7 * 200_000;
        entry["netin"] = Counter(net, g.VmId);
        entry["netout"] = Counter(net * 0.5, g.VmId + 1);
        entry["diskread"] = Counter(disk, g.VmId + 2);
        entry["diskwrite"] = Counter(disk * 0.6, g.VmId + 3);
    }

    /// <summary>Smooth value between 0 and 1, specific to <paramref name="seed" />, changing over a period of about <paramref name="seconds" />.</summary>
    private static double Wobble(int seed, double seconds) => Smooth(seed, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 / seconds);
}
