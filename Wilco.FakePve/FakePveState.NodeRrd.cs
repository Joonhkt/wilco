namespace Wilco.FakePve;

/// <summary>History of a node (GET /nodes/{node}/rrddata): CPU and RAM undulating around the current load, with a peak during the day.</summary>
public sealed partial class FakePveState
{
    internal List<Dictionary<string, object?>> NodeRrd(string node, string timeframe)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (Options.Showcase)
                return ShowcaseNodeRrd(node, timeframe);
            var index = _Nodes.FindIndex(n => n.Name == node);
            var n = _Nodes[index];
            var guests = _Guests.Where(g => g.Node == node).ToList();
            var cpuNow = n.Online ? 0.05 + guests.Where(g => g.Status == "running").Sum(g => CpuOf(g) * g.Cores) / n.Cores : 0;
            var memNow = n.Online ? n.BaseMem + guests.Sum(g => g.Mem) : 0;
            var step = RrdStep(timeframe);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / step * step;
            var points = new List<Dictionary<string, object?>>();
            for (var i = 69; i >= 0; i--)
            {
                var time = now - i * step;
                // Undulation specific to each node; CPU peak around the middle of the period (night processing).
                var wave = 0.5 + 0.5 * Math.Sin((time / (double)step + index * 7) / 5.0);
                var burst = i is >= 30 and <= 33 ? 0.35 + 0.1 * index : 0;
                // Over a month or a year, RAM rises gently up to today (dashboard trend).
                var growth = timeframe is "month" or "year" ? 1 - 0.004 * i : 1;
                points.Add(new Dictionary<string, object?>
                {
                    ["time"] = time, ["cpu"] = n.Online ? Math.Round(Math.Min(1, cpuNow * (0.6 + 0.6 * wave) + burst), 4) : null,
                    ["maxcpu"] = n.Cores, ["memused"] = n.Online ? memNow * (0.9 + 0.12 * wave) * growth : null, ["memtotal"] = n.MaxMem,
                    ["loadavg"] = n.Online ? Math.Round(n.Cores * cpuNow * (0.6 + 0.6 * wave), 2) : null, ["iowait"] = n.Online ? 0.004 * wave : null,
                    ["netin"] = n.Online ? 200000 + 800000 * wave : null, ["netout"] = n.Online ? 100000 + 400000 * wave : null,
                    ["rootused"] = n.Disk, ["roottotal"] = n.MaxDisk,
                    // Swap: that of the node status (64 MiB more per rank), undulating a little.
                    ["swapused"] = n.Online ? Math.Round((index + 1) * (64L << 20) * (0.9 + 0.2 * wave)) : null, ["swaptotal"] = 8L << 30,
                    // Proxmox VE 9 fields: available RAM, ZFS ARC, PSI pressure (% of time, average over the step).
                    ["memavailable"] = n.Online ? n.MaxMem - memNow * (0.9 + 0.12 * wave) * growth : null,
                    ["arcsize"] = n.Online ? (2L << 30) + index * (512L << 20) : null,
                    ["pressurecpusome"] = n.Online ? Math.Round(2 + 6 * wave + 20 * burst, 2) : null,
                    ["pressureiosome"] = n.Online ? Math.Round(0.5 + 2 * wave, 2) : null, ["pressureiofull"] = n.Online ? Math.Round(0.2 + wave, 2) : null,
                    ["pressurememorysome"] = n.Online ? 0.0 : null, ["pressurememoryfull"] = n.Online ? 0.0 : null
                });
            }

            return points;
        }
    }

    /// <summary>
    ///     GET /nodes/{node}/storage/{storage}/rrddata: usage (used / total, bytes) of a storage, rising gently up to
    ///     the current usage, with a peak of a few percent during the day (backup pruned since).
    /// </summary>
    internal List<Dictionary<string, object?>> StorageRrd(string node, string storage, string timeframe)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node))
                    ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            var step = RrdStep(timeframe);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / step * step;
            var points = new List<Dictionary<string, object?>>();
            for (var i = 69; i >= 0; i--)
            {
                var burst = i is >= 18 and <= 22 ? 0.06 * s.Total : 0;
                var used = Math.Min(s.Total, UsedOn(s, node) * (1 - 0.002 * i) + burst);
                points.Add(new Dictionary<string, object?> { ["time"] = now - i * step, ["used"] = Math.Round(used), ["total"] = s.Total });
            }

            return points;
        }
    }
}
