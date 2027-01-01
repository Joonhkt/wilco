using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Next step for a reading: extend the open interval, close it and open another, or start over after a gap.</summary>
public enum AvailabilityStep
{
    /// <summary>Same state, no gap: the end of the open interval moves to the reading.</summary>
    Extend,

    /// <summary>State changed, no gap: the open interval ends at the reading, a new one starts at the reading.</summary>
    Switch,

    /// <summary>First reading, or gap longer than the tolerance (application stopped): the open interval keeps its end, a new one starts.</summary>
    Restart
}

/// <summary>What a connection check pass read from a datacenter or a PBS, for availability.</summary>
/// <param name="Kind">Datacenter (PVE) or PBS.</param>
/// <param name="Reachable">At least one entry node answered.</param>
/// <param name="Failure">Reason for the failure when nothing answered.</param>
/// <param name="Failures">Consecutive failures (this one included).</param>
/// <param name="FailuresBeforeDown">Consecutive failures before "unreachable" (badge setting).</param>
/// <param name="ClusterRead">Cluster state read (cluster/status), PVE only.</param>
/// <param name="Quorate">Quorum (null: single node, no cluster).</param>
/// <param name="Nodes">Cluster nodes and their online state.</param>
/// <param name="DatastoresFailed">PBS: listing the datastores failed (other than token rights).</param>
/// <param name="NodesInMaintenance">Nodes with a maintenance started by the application in progress.</param>
/// <param name="ClusterMaintenance">Update of the whole cluster in progress (each node goes into maintenance in turn).</param>
public sealed record AvailabilityProbe(
    EndpointKind Kind,
    bool Reachable,
    ProbeFailure Failure,
    int Failures,
    int FailuresBeforeDown,
    bool ClusterRead,
    bool? Quorate,
    IReadOnlyList<(string Name, bool Online)> Nodes,
    bool DatastoresFailed,
    IReadOnlySet<string> NodesInMaintenance,
    bool ClusterMaintenance);

/// <summary>
///     Availability (SLA): readings taken from the connection check, arranged into intervals (start, end, state), then the availability
///     % of a period. A period without readings (application stopped) counts neither for nor against; a maintenance started by
///     the application is excluded; measurement starts when it is put into service (Proxmox keeps no reliable downtime history).
/// </summary>
public static class AvailabilityRules
{
    /// <summary>
    ///     Readings of a pass. Nothing is recorded (the gap is filled by the tolerance, or left without measurement) when the failure comes from
    ///     the application (token, certificate, module), on an isolated failure, or when the cluster state could not be read. Cluster unreachable: down,
    ///     its nodes without measurement (nothing is known about them).
    /// </summary>
    public static IReadOnlyList<AvailabilityObservation> Observe(AvailabilityProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var maintenance = probe.ClusterMaintenance || probe.NodesInMaintenance.Count > 0;
        var top = probe.Kind == EndpointKind.Pbs ? AvailabilityKind.Pbs : AvailabilityKind.Cluster;
        if (!probe.Reachable)
        {
            if (probe.Failure is ProbeFailure.Token or ProbeFailure.Certificate or ProbeFailure.Module || probe.Failures < Math.Max(1, probe.FailuresBeforeDown))
                return [];
            return [new AvailabilityObservation(top, "", top == AvailabilityKind.Cluster && maintenance ? AvailabilityState.Maintenance : AvailabilityState.Down)];
        }

        if (probe.Kind == EndpointKind.Pbs)
            return [new AvailabilityObservation(AvailabilityKind.Pbs, "", probe.DatastoresFailed ? AvailabilityState.Down : AvailabilityState.Up)];
        if (!probe.ClusterRead)
            return [];

        var cluster = probe.Quorate == false ? maintenance ? AvailabilityState.Maintenance : AvailabilityState.Down : AvailabilityState.Up;
        return
        [
            new AvailabilityObservation(AvailabilityKind.Cluster, "", cluster),
            .. probe.Nodes.Select(n => new AvailabilityObservation(AvailabilityKind.Node, n.Name,
                probe.ClusterMaintenance || probe.NodesInMaintenance.Contains(n.Name) ? AvailabilityState.Maintenance
                : n.Online ? AvailabilityState.Up : AvailabilityState.Down))
        ];
    }

    /// <summary>Next step for a reading <paramref name="state" /> at <paramref name="at" />, the open interval being <paramref name="open" />.</summary>
    public static AvailabilityStep Next(AvailabilitySpan? open, AvailabilityState state, DateTimeOffset at, TimeSpan gap)
    {
        if (open is null || at - open.End > gap || at < open.End)
            return AvailabilityStep.Restart;
        return open.State == state ? AvailabilityStep.Extend : AvailabilityStep.Switch;
    }

    /// <summary>
    ///     Availability over [<paramref name="from" />, <paramref name="to" />]: intervals cut at the bounds, period counted from the first
    ///     reading if it falls within. % = online / (online + down); maintenance and time without measurement kept apart.
    /// </summary>
    public static AvailabilityFiguresDto Compute(IEnumerable<AvailabilitySpan> spans, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var all = spans.Where(s => s.End >= s.Start).OrderBy(s => s.Start).ToList();
        if (all.Count == 0 || to <= from)
            return new AvailabilityFiguresDto();

        var clipped = all.Where(s => s.End > from && s.Start < to)
            .Select(s => s with { Start = Max(s.Start, from), End = Min(s.End, to) })
            .ToList();
        var first = all[0].Start;
        var start = Max(from, first);
        if (start >= to)
            return new AvailabilityFiguresDto();

        TimeSpan up = TimeSpan.Zero, down = TimeSpan.Zero, maintenance = TimeSpan.Zero, covered = TimeSpan.Zero;
        var outages = 0;
        AvailabilitySpan? previous = null;
        var coveredUntil = start;
        foreach (var span in clipped)
        {
            var length = span.End - span.Start;
            switch (span.State)
            {
                case AvailabilityState.Up:
                    up += length;
                    break;
                case AvailabilityState.Down:
                    down += length;
                    // One outage: down intervals that touch each other make only one (readings resumed after a brief gap).
                    if (previous is not { State: AvailabilityState.Down } || previous.End < span.Start)
                        outages++;
                    break;
                default:
                    maintenance += length;
                    break;
            }

            // Time covered: merged intervals (two subjects do not overlap, but two APIs on one database could).
            var s = Max(span.Start, coveredUntil);
            if (span.End > s)
            {
                covered += span.End - s;
                coveredUntil = span.End;
            }

            previous = span;
        }

        var measured = up + down;
        return new AvailabilityFiguresDto
        {
            Percent = measured > TimeSpan.Zero ? up / measured * 100 : null,
            Outages = outages,
            DownSeconds = (long)Math.Round(down.TotalSeconds),
            MaintenanceSeconds = (long)Math.Round(maintenance.TotalSeconds),
            UnmeasuredSeconds = Math.Max(0, (long)Math.Round((to - start - covered).TotalSeconds)),
            Since = first > from ? first : null
        };
    }

    /// <summary>Color of a %: "ok" from the target up, "warn" below it, "bad" under the red threshold, "muted" without measurement.</summary>
    public static string Level(double? percent, double objective, double critical) => percent switch
    {
        null => "muted",
        { } p when p >= objective => "ok",
        { } p when p >= Math.Min(critical, objective) => "warn",
        _ => "bad"
    };

    /// <summary>
    ///     "99.95%": two truncated decimals (never 100% with an outage, however short), "100%" without an outage, "—" without
    ///     measurement.
    /// </summary>
    public static string Format(double? percent)
    {
        if (percent is not { } p)
            return "—";
        if (p >= 100)
            return "100" + DisplayFormat.PercentSign;
        var truncated = Math.Min(99.99, Math.Floor(p * 100 + 1e-6) / 100);
        return truncated.ToString("0.##", CultureInfo.CurrentCulture) + DisplayFormat.PercentSign;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
