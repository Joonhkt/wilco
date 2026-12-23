using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Power of the Load report (pure core): peak, average and capacity read by the management card (Redfish Power). The card gives the
///     average and peak of its own window (often one hour), not those of the report period; without peak or average, the instantaneous value
///     stands in and the source says so (<see cref="LoadPowerNodeDto.Instantaneous" />).
/// </summary>
internal static class LoadPowerRules
{
    /// <summary>One node per host whose card gave a consumption; null if no card gave anything (the screen says "not read yet").</summary>
    public static LoadPowerDto? Build(IEnumerable<string> nodes, IReadOnlyDictionary<string, NodeHardwareSpecs?> specs, DateTimeOffset? readAt)
    {
        var rows = new List<LoadPowerNodeDto>();
        foreach (var node in nodes.Order(StringComparer.Ordinal))
        {
            if (specs.GetValueOrDefault(node)?.Power is not { } power || (power.PeakWatts ?? power.CurrentWatts) is null)
                continue;
            var instantaneous = power.PeakWatts is null;
            rows.Add(new LoadPowerNodeDto
            {
                Node = node, PeakWatts = power.PeakWatts ?? power.CurrentWatts, AverageWatts = power.AverageWatts, CurrentWatts = power.CurrentWatts,
                CapacityWatts = power.CapacityWatts, Instantaneous = instantaneous, IntervalMinutes = instantaneous ? null : power.IntervalMinutes,
                ProjectedPeakWatts = null, Trace = Trace(power, instantaneous, readAt)
            });
        }

        return rows.Count > 0 ? new LoadPowerDto { Nodes = rows } : null;
    }

    /// <summary>Share of the peak in the capacity (%); null without capacity.</summary>
    public static double? Percent(LoadPowerNodeDto node) => node is { PeakWatts: { } peak, CapacityWatts: > 0 and var capacity } ? peak / capacity * 100 : null;

    private static LoadTraceDto Trace(NodePowerSpecs power, bool instantaneous, DateTimeOffset? readAt) => new()
    {
        Sources = [LoadSource.Redfish], To = readAt,
        From = readAt is { } at && !instantaneous && power.IntervalMinutes is { } minutes ? at.AddMinutes(-minutes) : readAt,
        StepSeconds = !instantaneous && power.IntervalMinutes is { } window ? window * 60L : null
    };
}
