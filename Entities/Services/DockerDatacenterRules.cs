using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Content of a tab of the Docker page: the list, only the VMs to connect, or the empty screen.</summary>
public enum DockerTabBody
{
    List,
    Candidates,
    Empty
}

/// <summary>
///     Pure core of "Docker by datacenter": one tab per datacenter of the scope (0 included), what a tab
///     shows, the "hosts" tile, the last successful reading of a host that became unreadable. Tested.
/// </summary>
public static class DockerDatacenterRules
{
    /// <summary>Tabs: the datacenters of the scope, plus those of a host absent from the list, by name.</summary>
    public static IReadOnlyList<DatacenterRef> Tabs(IEnumerable<DatacenterRef> datacenters, IEnumerable<DockerHostDto> hosts)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(hosts);
        var all = datacenters.ToList();
        foreach (var host in hosts)
            if (all.All(d => d.Id != host.DatacenterId))
                all.Add(new DatacenterRef(host.DatacenterId, host.DatacenterName, host.Protection));
        return [.. all.DistinctBy(d => d.Id).OrderBy(d => d.Name, StringComparer.CurrentCulture)];
    }

    /// <summary>A tab without a connected host shows its VMs to connect, or the empty screen.</summary>
    public static DockerTabBody Body(int hosts, int candidates) =>
        hosts > 0 ? DockerTabBody.List : candidates > 0 ? DockerTabBody.Candidates : DockerTabBody.Empty;

    /// <summary>"hosts" tile: the number of failed hosts if any (red tile), otherwise that of hosts.</summary>
    public static (int Value, bool Failed) HostsTile(int hosts, int failed) => failed > 0 ? (failed, true) : (hosts, false);

    /// <summary>
    ///     Reading returned: when failed, it carries the last successful reading (<paramref name="previous" />, or the one it kept), to
    ///     grey out its containers with their time rather than making them disappear.
    /// </summary>
    public static DockerHostReadDto WithLast(DockerHostReadDto read, DockerHostReadDto? previous)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.Error is null || previous is null)
            return read;
        return read with { Last = previous.Error is null ? previous with { Last = null } : previous.Last };
    }

    /// <summary>Containers and stacks to show: the successful reading, or the last successful one of a failed host; null otherwise.</summary>
    public static DockerHostReadDto? Shown(DockerHostReadDto? read) => read is null ? null : read.Error is null ? read : read.Last;

    /// <summary>The host VM is stopped (neither running nor paused): no SSH reading, "stopped VM" and "Start".</summary>
    public static bool IsStopped(GuestSummary host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.Status == GuestStatuses.Stopped;
    }

    /// <summary>Failed host: the reading failed for a reason other than a stopped VM (which is not an outage).</summary>
    public static bool IsFailure(DockerHostReadDto? read) => read is { Error: not null, Stopped: false };

    /// <summary>Failed host whose shown containers are those of a past reading (greyed rows, without box or action).</summary>
    public static bool IsStale(DockerHostReadDto? read) => read is { Error: not null, Last: not null };
}
