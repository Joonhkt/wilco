using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     Last reading of the Datacenters page, kept for the lifetime of the circuit (otherwise ~5 s on each opening): coming back shows it
///     right away, then the page is read again in the background. Kept for whoever is looking at it (<see cref="ViewAsState.Target" />): a
///     "View as" never reuses
///     the reading made under another identity.
/// </summary>
internal sealed class DatacentersHomeState
{
    private (string? Viewer, IReadOnlyList<DatacenterNodesDto> Data, HealthReportDto? Health)? _Kept;

    /// <summary>Last reading made for <paramref name="viewer" /> (null: oneself); nothing if it was made for someone else.</summary>
    public (IReadOnlyList<DatacenterNodesDto> Data, HealthReportDto? Health)? For(string? viewer) =>
        _Kept is { } kept && string.Equals(kept.Viewer, viewer, StringComparison.Ordinal) ? (kept.Data, kept.Health) : null;

    public void Keep(string? viewer, IReadOnlyList<DatacenterNodesDto> data, HealthReportDto? health) => _Kept = (viewer, data, health);
}
