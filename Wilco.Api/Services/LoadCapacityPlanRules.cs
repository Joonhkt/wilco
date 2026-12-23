using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Services;

/// <summary>Figures kept from a reference (aggregates only, never the series): one set for the cluster, one per node.</summary>
internal sealed record LoadSnapshotFigures(double? CpuP95, double? RamP95, double? IowaitP95, double? Contention, int? Limits);

internal sealed record LoadSnapshotNode(string Node, LoadSnapshotFigures Figures);

/// <summary>Compact snapshot of a capacity, saved as JSON as a reference.</summary>
internal sealed record LoadCapacitySnapshot(LoadSnapshotFigures Cluster, IReadOnlyList<LoadSnapshotNode> Nodes);

/// <summary>Active reference read from the database, ready to compare.</summary>
internal sealed record LoadStoredReference(DateTimeOffset SavedAt, string SavedBy, string Timeframe, string Cf, LoadCapacitySnapshot Snapshot);

/// <summary>
///     Capacity, target CPU and before / after (pure core): projection with the threads of the ordered CPUs (load, margin, N-1),
///     compact snapshot of a reference and current − reference deltas.
/// </summary>
internal static class LoadCapacityPlanRules
{
    /// <summary>Sets the target CPUs, the projection and the reference on the capacity of a block; block without capacity: unchanged.</summary>
    public static LoadDatacenterDto Apply(LoadDatacenterDto dc, IReadOnlyList<LoadCpuTargetDto> targets, LoadStoredReference? reference)
    {
        if (dc.Capacity is not { } capacity)
            return dc;
        var byNode = targets.ToDictionary(t => t.Node, StringComparer.Ordinal);
        var projection = Projection(capacity, byNode);
        capacity = capacity with
        {
            CpuTargets = [.. targets.OrderBy(t => t.Node, StringComparer.Ordinal)],
            Projection = projection,
            CpuSplit = capacity.CpuSplit with { TargetThreads = projection?.TargetThreads },
            Health = [.. capacity.Health.Select(h => h with { CpuTarget = byNode.TryGetValue(h.Node, out var t) ? t.Model : null })],
            Reference = reference is null ? null : Compare(reference, Snapshot(dc with { Capacity = capacity }))
        };
        return dc with { Capacity = capacity };
    }

    /// <summary>Load and margin recomputed with the target threads; null without a target or without threads read.</summary>
    internal static LoadCpuProjectionDto? Projection(LoadCapacityDto capacity, IReadOnlyDictionary<string, LoadCpuTargetDto> targets)
    {
        var nodes = capacity.Concurrency.Where(c => c.Node is not null).ToList();
        if (targets.Count == 0 || nodes.Count == 0)
            return null;
        double Target(LoadConcurrencyDto c) => targets.TryGetValue(c.Node!, out var t) ? t.Threads : c.Threads ?? 0;
        var threads = nodes.Sum(c => c.Threads ?? 0);
        var target = nodes.Sum(Target);
        if (target <= 0)
            return null;
        var used = capacity.Concurrency.FirstOrDefault(c => c.Node is null)?.HostThreadsP95 ?? Sum(nodes.Select(c => c.HostThreadsP95));
        var n1 = capacity.N1;
        var left = n1 is null ? (double?)null : target - nodes.Where(c => c.Node == n1.Node).Sum(Target);
        var n1Used = n1?.CpuUsedP95 ?? used;
        var n1Percent = left > 0 && n1Used is { } u ? u / left.Value * 100 : (double?)null;
        return new LoadCpuProjectionDto
        {
            Threads = threads, TargetThreads = target, UsedP95 = used,
            Percent = threads > 0 && used is { } a ? a / threads * 100 : null,
            TargetPercent = used / target * 100,
            Margin = used is { } b ? target * capacity.Thresholds.CpuPercent / 100 - b : null,
            N1Node = n1?.Node, N1Percent = n1Percent, N1Fits = n1 is null ? null : n1Percent is { } p && p <= 100
        };
    }

    /// <summary>Compact snapshot: p95 of CPU, RAM and IOwait, average contention (PSI) and number of limiting factors.</summary>
    internal static LoadCapacitySnapshot Snapshot(LoadDatacenterDto dc)
    {
        var capacity = dc.Capacity ?? new LoadCapacityDto();
        var psi = dc.Hosts.ToDictionary(h => h.Node, h => h.Cpu.Average, StringComparer.Ordinal);
        var nodes = capacity.Hosts.Select(h => new LoadSnapshotNode(h.Node, new LoadSnapshotFigures(P95(h.Axes, LoadAxis.Cpu), P95(h.Axes, LoadAxis.Ram),
            P95(h.Axes, LoadAxis.Iowait), psi.GetValueOrDefault(h.Node), capacity.Limits.Count(l => l.Nodes.Contains(h.Node))))).ToList();
        var cluster = new LoadSnapshotFigures(P95(capacity.Axes, LoadAxis.Cpu), P95(capacity.Axes, LoadAxis.Ram), P95(capacity.Axes, LoadAxis.Iowait),
            psi.Values.Where(v => v is not null).DefaultIfEmpty().Max(), capacity.Limits.Count);
        return new LoadCapacitySnapshot(cluster, nodes);
    }

    /// <summary>Deltas: the cluster first, then each node present in the reference or the current one.</summary>
    internal static LoadReferenceDto Compare(LoadStoredReference reference, LoadCapacitySnapshot current)
    {
        var rows = Rows(null, reference.Snapshot.Cluster, current.Cluster, true).ToList();
        var before = reference.Snapshot.Nodes.ToDictionary(n => n.Node, n => n.Figures, StringComparer.Ordinal);
        var now = current.Nodes.ToDictionary(n => n.Node, n => n.Figures, StringComparer.Ordinal);
        foreach (var node in before.Keys.Union(now.Keys).Order(StringComparer.Ordinal))
            rows.AddRange(Rows(node, before.GetValueOrDefault(node), now.GetValueOrDefault(node), false));
        return new LoadReferenceDto { SavedAt = reference.SavedAt, SavedBy = reference.SavedBy, Timeframe = reference.Timeframe, Cf = reference.Cf, Rows = rows };
    }

    private static IEnumerable<LoadReferenceRowDto> Rows(string? node, LoadSnapshotFigures? before, LoadSnapshotFigures? now, bool limits)
    {
        yield return Row(node, Messages.Load_Reference_Cpu, before?.CpuP95, now?.CpuP95);
        yield return Row(node, Messages.Load_Reference_Ram, before?.RamP95, now?.RamP95);
        yield return Row(node, Messages.Load_Reference_Iowait, before?.IowaitP95, now?.IowaitP95);
        yield return Row(node, Messages.Load_Reference_Contention, before?.Contention, now?.Contention);
        if (limits)
            yield return Row(node, Messages.Load_Reference_Limits, before?.Limits, now?.Limits);
    }

    private static LoadReferenceRowDto Row(string? node, string measure, double? before, double? now) =>
        new() { Node = node, Measure = measure, Reference = Round(before), Current = Round(now) };

    private static double? Round(double? value) => value is { } v ? Math.Round(v, 1) : null;
    private static double? P95(IReadOnlyList<LoadFillDto> axes, LoadAxis axis) => axes.FirstOrDefault(a => a.Axis == axis)?.P95;

    private static double? Sum(IEnumerable<double?> values)
    {
        var known = values.Where(v => v is not null).ToList();
        return known.Count == 0 ? null : known.Sum();
    }
}
