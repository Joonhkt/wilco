using Entities.Models;

namespace Entities.Services;

/// <summary>
///     VM page: the running/stopped state follows the live feed (reading every 3 s) instead of only being read again with the ↻ button. The
///     reading only contains running VMs; the page is read again when it contradicts what the page shows.
/// </summary>
public static class GuestLiveStateRules
{
    /// <summary>Minimum delay between two reloads triggered by the live feed, so as never to loop if the live feed and the API diverge.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     Does the reading contradict the page? Yes when the VM appears in it while the page says it is stopped or paused, when it does not
    ///     appear while the page says it is running, or when it appears on another node (migration). Never without a reading nor with an
    ///     unreachable datacenter.
    /// </summary>
    public static bool Contradicts(bool shownRunning, string? shownNode, LiveSampleDto? latest, int vmId)
    {
        if (latest is not { Reachable: true })
            return false;
        var point = latest.Guests.FirstOrDefault(g => g.VmId == vmId);
        return point is null ? shownRunning : !shownRunning || (shownNode is not null && point.Node != shownNode);
    }

    /// <summary>
    ///     Should the page be read again? Only when two readings in a row (the second more recent than the first) contradict the page, so as not
    ///     to react to a reading taken before subscribing to this VM, and no more than once per <see cref="MinimumGap" />.
    ///     <paramref name="firstContradiction" />: time of the first contradicting reading seen (null: none), updated by the caller.
    /// </summary>
    public static bool ShouldReload(DateTimeOffset? firstContradiction, DateTimeOffset latestAt, DateTimeOffset? lastReload, DateTimeOffset now) =>
        firstContradiction is { } first && latestAt > first && (lastReload is not { } last || now - last >= MinimumGap);
}
