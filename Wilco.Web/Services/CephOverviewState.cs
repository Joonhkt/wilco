using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     Last Ceph view of each datacenter, kept for the lifetime of the circuit (otherwise the spinner turns for a second on each return to
///     the tab): coming back shows it right away, then Ceph is read again in the background. Kept for whoever is looking at it
///     (<see cref="ViewAsState.Target" />): a "View as" never reuses a view read under another identity.
/// </summary>
internal sealed class CephOverviewState
{
    private readonly Dictionary<(string Viewer, string DatacenterId), CephOverviewDto> _Kept = [];

    /// <summary>Last view of <paramref name="datacenterId" /> read for <paramref name="viewer" /> (null: oneself); null otherwise.</summary>
    public CephOverviewDto? For(string? viewer, string datacenterId) => _Kept.GetValueOrDefault((viewer ?? "", datacenterId));

    public void Keep(string? viewer, string datacenterId, CephOverviewDto overview) => _Kept[(viewer ?? "", datacenterId)] = overview;
}
