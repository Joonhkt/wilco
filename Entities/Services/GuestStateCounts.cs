using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>VMs counted by state (templates excluded): running, stopped, others (paused, suspended, unknown).</summary>
public readonly record struct GuestStateCounts(int Running, int Stopped, int Other)
{
    public static GuestStateCounts Of(IEnumerable<GuestSummary> guests)
    {
        var list = guests.Where(g => !g.IsTemplate).ToList();
        var running = list.Count(g => g.IsRunning);
        var stopped = list.Count(g => g.Status == GuestStatuses.Stopped);
        return new GuestStateCounts(running, stopped, list.Count - running - stopped);
    }
}
