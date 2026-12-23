using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>What is added to the cluster in the simulator: number of VMs, vCPUs and RAM (GiB) of each.</summary>
public sealed record LoadWhatIfInput(int Count, int Vcpu, int RamGib)
{
    /// <summary>At least one VM with at least one vCPU or some RAM.</summary>
    public bool IsEmpty => Count <= 0 || (Vcpu <= 0 && RamGib <= 0);
}

/// <summary>Fill of an axis (CPU or RAM) before and after the addition, in %; <see cref="Tone" />: ok, warn (above the threshold) or bad (over 100%).</summary>
public sealed record LoadWhatIfAxis(LoadAxis Axis, double? Before, double? After, string Tone);

/// <summary>Loss of the largest node after the addition: CPU and RAM in % of what remains, and whether everything still fits.</summary>
public sealed record LoadWhatIfN1(string Node, bool Fits, double? CpuPercent, double? RamPercent, string CpuTone, string RamTone);

/// <summary>Simulator result: CPU and RAM axes, N-1 line, limiting axis (null: nothing exceeds its threshold).</summary>
public sealed record LoadWhatIfResult(IReadOnlyList<LoadWhatIfAxis> Axes, LoadWhatIfN1? N1, LoadAxis? Limiting)
{
    public LoadWhatIfAxis? Axis(LoadAxis axis) => Axes.FirstOrDefault(a => a.Axis == axis);
}

/// <summary>
///     "What if I add N VMs" simulator, pure core: the computation runs on the report already read, nothing is written. VM RAM counts
///     for what it is (rule "VM RAM = used RAM"). The added CPU is the number of vCPUs, scaled to what the cluster
///     consumes today per running vCPU (threads used at p95 / running vCPUs); without this measurement, each vCPU counts as a whole
///     thread (worst case). Storage is not simulated: no disk is entered.
/// </summary>
public static class LoadWhatIfRules
{
    /// <summary>Input bounds, for the screen and for the computation.</summary>
    public const int MaxCount = 500;
    public const int MaxVcpu = 256;
    public const int MaxRamGib = 4096;

    private const double GibBytes = 1073741824d;

    public static LoadWhatIfResult? Simulate(LoadCapacityDto capacity, LoadWhatIfInput input)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        ArgumentNullException.ThrowIfNull(input);
        if (input.IsEmpty)
            return null;
        var count = Math.Clamp(input.Count, 0, MaxCount);
        var vcpu = Math.Clamp(input.Vcpu, 0, MaxVcpu) * (double)count;
        var ram = Math.Clamp(input.RamGib, 0, MaxRamGib) * GibBytes * count;
        var thresholds = capacity.Thresholds;
        var perVcpu = capacity.N1 is { CpuUsedP95: { } clusterUsed, VcpuRunning: > 0 } running ? clusterUsed / running.VcpuRunning : 1d;
        var addedThreads = vcpu * perVcpu;

        var axes = new List<LoadWhatIfAxis>();
        foreach (var fill in capacity.Axes.Where(a => a.Axis is LoadAxis.Cpu or LoadAxis.Ram))
        {
            var added = fill.Axis == LoadAxis.Cpu ? addedThreads : ram;
            var threshold = fill.Axis == LoadAxis.Cpu ? thresholds.CpuPercent : thresholds.RamPercent;
            double? after = fill is { Used: { } fillUsed, Total: > 0 } ? (fillUsed + added) / fill.Total * 100 : null;
            axes.Add(new LoadWhatIfAxis(fill.Axis, fill.P95, after, Tone(after, threshold)));
        }

        LoadWhatIfN1? lost = null;
        if (capacity.N1 is { } n)
        {
            double? cpu = n is { CpuUsedP95: { } cpuUsed, ThreadsLeft: > 0 } ? (cpuUsed + addedThreads) / n.ThreadsLeft * 100 : null;
            double? mem = n.RamLeft > 0 ? (n.RamAllocatedRunning + ram) / n.RamLeft * 100 : null;
            var cpuTone = Tone(cpu, thresholds.CpuPercent);
            var memTone = Tone(mem, thresholds.RamPercent);
            lost = new LoadWhatIfN1(n.Node, cpuTone != "bad" && memTone != "bad", cpu, mem, cpuTone, memTone);
        }

        // Limiting: the axis furthest ahead relative to its threshold, if it exceeds it.
        var limiting = axes.Where(a => a.After is not null && a.Tone != "ok")
            .OrderByDescending(a => a.After!.Value / (a.Axis == LoadAxis.Cpu ? thresholds.CpuPercent : thresholds.RamPercent))
            .Select(a => (LoadAxis?)a.Axis).FirstOrDefault();
        return new LoadWhatIfResult(axes, lost, limiting);
    }

    /// <summary>Tone of a projected fill: bad above 100%, warn above the threshold, ok otherwise; ok without a measurement.</summary>
    public static string Tone(double? percent, int threshold) => percent switch
    {
        > 100 => "bad",
        { } p when p > threshold => "warn",
        _ => "ok"
    };

    /// <summary>"with +10 VMs: 78%" under a tile.</summary>
    public static string TileLine(LoadWhatIfInput input, LoadWhatIfAxis axis)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(axis);
        return T("Avec +{0} : {1}", Words.N(input.Count, "VM", T("VM@@pluriel")), LoadCapacityTopDisplay.Pct(axis.After));
    }

    /// <summary>Result sentence: what becomes limiting, or "everything fits".</summary>
    public static string Summary(LoadWhatIfResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var n1 = result.N1 is { Fits: false } ? T("Sans {0}, ça ne tient plus.", result.N1.Node) : null;
        var head = result.Limiting is { } axis
            ? T("{0} devient limitant.", LoadCapacityTopDisplay.AxisLabel(axis))
            : T("Le cluster tient.");
        return n1 is null ? head : $"{head} {n1}";
    }
}
