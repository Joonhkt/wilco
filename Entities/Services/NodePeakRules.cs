using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Measurement of a node followed by the "peak above the threshold" check of Health.</summary>
public enum NodePeakMetric
{
    Cpu,
    Memory,
    RootDisk
}

/// <summary>Thresholds (fractions 0..1) beyond which a peak of the period is raised as an alert.</summary>
public sealed record NodePeakThresholds(double Cpu, double Memory, double RootDisk)
{
    public double Of(NodePeakMetric metric) => metric switch
    {
        NodePeakMetric.Cpu => Cpu,
        NodePeakMetric.Memory => Memory,
        _ => RootDisk
    };
}

/// <summary>A peak of the period above the threshold: measurement, fraction reached and instant (Unix seconds).</summary>
public sealed record NodePeakBreach(NodePeakMetric Metric, double Peak, long Time)
{
    public DateTimeOffset At => DateTimeOffset.FromUnixTimeSeconds(Time);
}

/// <summary>
///     Pure core of the Health check "peak above the threshold over the period": a node whose CPU, RAM or system disk
///     exceeded its threshold during the period, even if it has come back down since. The series are those already kept in the background for the
///     "max 24 h" values (rrddata "day", MAX consolidation): the maximum is taken by <see cref="UsagePeak.Peak" />, with its instant.
/// </summary>
public static class NodePeakRules
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Peaks above the threshold since <paramref name="since" /> (Unix seconds), in the order CPU, RAM, system disk.</summary>
    public static IReadOnlyList<NodePeakBreach> Breaches(IReadOnlyList<UsageSample> cpu, IReadOnlyList<UsageSample> memory,
        IReadOnlyList<UsageSample> rootDisk, NodePeakThresholds thresholds, long since)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        var breaches = new List<NodePeakBreach>();
        foreach (var (metric, samples) in new[] { (NodePeakMetric.Cpu, cpu), (NodePeakMetric.Memory, memory), (NodePeakMetric.RootDisk, rootDisk) })
        {
            if (UsagePeak.Peak(samples ?? [], since) is { } peak && peak.Fraction >= thresholds.Of(metric))
                breaches.Add(new NodePeakBreach(metric, peak.Fraction, peak.Time));
        }

        return breaches;
    }

    /// <summary>Start of the audit detail of a migration that left <paramref name="node" />: "pve1 → " (followed by the destination node).</summary>
    public static string MigrationFrom(string node) => $"{node} → ";

    /// <summary>
    ///     "Peak" item already relieved: instant (Unix seconds) of the last migration of a VM out of <paramref name="node" />,
    ///     launched after the peak and not failed (running ones included); null without it.
    /// </summary>
    public static long? ReliefAfter(IEnumerable<AuditEntryDto> migrations, string node, long peakTime)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        return migrations.Where(m => m.Action == AuditActions.Migrate && AuditDisplay.Status(m) != AuditEntryStatus.Error
                                     && m.Timestamp.ToUnixTimeSeconds() > peakTime
                                     && (m.Details ?? "").StartsWith(MigrationFrom(node), StringComparison.Ordinal))
            .Select(m => (long?)m.Timestamp.ToUnixTimeSeconds()).Max();
    }

    /// <summary>
    ///     Peak measured AFTER the action that relieved the node: readings taken at least one step (<paramref name="step" />) after it, the reading that
    ///     overlaps it possibly carrying the old peak; null as long as none exceeds the threshold.
    /// </summary>
    public static NodePeakBreach? PeakAfterRelief(NodePeakMetric metric, IReadOnlyList<UsageSample> samples, double threshold, long relief, long step) =>
        UsagePeak.Peak(samples ?? [], relief + step) is { } peak && peak.Fraction >= threshold ? new NodePeakBreach(metric, peak.Fraction, peak.Time) : null;

    /// <summary>Name of the measurement in a title: "CPU", "RAM", "system disk".</summary>
    public static string MetricLabel(NodePeakMetric metric) => metric switch
    {
        NodePeakMetric.Cpu => Messages.Health_NodePeak_Cpu,
        NodePeakMetric.Memory => Messages.Health_NodePeak_Memory,
        _ => Messages.Health_NodePeak_RootDisk
    };

    /// <summary>Title of the item: "pve1: CPU peak at 96% on 07/10 at 14:30 (last 24 hours)".</summary>
    public static string Title(string node, NodePeakBreach breach, int hours) =>
        string.Format(_Culture, Messages.Health_NodePeak, node, MetricLabel(breach.Metric), GuestSheetRules.WholePercent(breach.Peak),
            breach.At.ToLocalTime().ToString("dd/MM", _Culture), breach.At.ToLocalTime().ToString("HH:mm", _Culture), hours);

    /// <summary>Detail of the item: the threshold crossed and that the value may have come back down since.</summary>
    public static string Detail(NodePeakBreach breach, NodePeakThresholds thresholds) =>
        string.Format(_Culture, Messages.Health_NodePeakDetail, GuestSheetRules.WholePercent(thresholds.Of(breach.Metric)));
}
