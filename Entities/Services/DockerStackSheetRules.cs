using Entities.Models;

namespace Entities.Services;

/// <summary>Figures of a stack, summed over its running containers (Summary tiles); null: nothing measured.</summary>
public sealed record DockerStackTotals(int Running, int Total, double? CpuPercent, long? MemoryBytes, int PublishedPorts);

/// <summary>Facts of a stack (Summary card): images, published ports, update at the registry, creation and age of the images.</summary>
public sealed record DockerStackFacts(IReadOnlyList<string> Images, IReadOnlyList<DockerPortDto> Ports, bool UpdateAvailable, DateTimeOffset? CreatedAt,
    DateTimeOffset? ImagesBuiltAt);

/// <summary>A stack of the side-by-side list: its host, its state, the open stack marked.</summary>
public sealed record DockerSideItem(string DatacenterId, int VmId, string Name, DockerStackState State, int Running, int Total, bool Current);

/// <summary>A host of the side-by-side list (header row) and its stacks.</summary>
public sealed record DockerSideGroup(string DatacenterId, int VmId, string HostName, IReadOnlyList<DockerSideItem> Stacks);

/// <summary>
///     Page of a stack modeled on the VM page: summed figures, facts, short list of the containers and side-by-side
///     list of the stacks (those of the host first, then the others). Pure core, tested; nothing is read again: the last reading of each host.
/// </summary>
public static class DockerStackSheetRules
{
    /// <summary>CPU and RAM summed over the running containers that have a measurement; published ports counted once (same host port).</summary>
    public static DockerStackTotals Sum(IReadOnlyCollection<DockerContainerDto> containers)
    {
        ArgumentNullException.ThrowIfNull(containers);
        var running = containers.Where(c => c.IsRunning).ToList();
        var cpu = running.Where(c => c.CpuPercent is not null).Select(c => c.CpuPercent!.Value).ToList();
        var mem = running.Where(c => c.MemoryBytes is > 0).Select(c => c.MemoryBytes!.Value).ToList();
        var ports = containers.SelectMany(c => c.Ports).Where(p => p.HostPort is not null).Select(p => (p.HostPort, p.Protocol)).Distinct().Count();
        return new DockerStackTotals(running.Count, containers.Count, cpu.Count > 0 ? cpu.Sum() : null, mem.Count > 0 ? mem.Sum() : null, ports);
    }

    /// <summary>Images (sorted, without duplicate), published ports (one per host port, sorted), update at the registry, oldest container, most recent image.</summary>
    public static DockerStackFacts Facts(string stack, IReadOnlyCollection<DockerContainerDto> containers, IReadOnlyCollection<string> updatableStacks)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(updatableStacks);
        var images = containers.Select(c => c.Image).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var ports = containers.SelectMany(c => c.Ports).Where(p => p.HostPort is not null).DistinctBy(p => (p.HostPort, p.Protocol)).OrderBy(p => p.HostPort).ToList();
        return new DockerStackFacts(images, ports, updatableStacks.Contains(stack, StringComparer.Ordinal),
            containers.Select(c => c.CreatedAt).Where(d => d is not null).Min(),
            containers.Select(c => c.ImageCreatedAt).Where(d => d is not null).Max());
    }

    /// <summary>Short list of the Summary: first what is not running (to look at), then by name; at most <paramref name="max" />, the rest counted ("+ N more").</summary>
    public static (IReadOnlyList<DockerContainerDto> Shown, int More) Short(IReadOnlyCollection<DockerContainerDto> containers, int max)
    {
        ArgumentNullException.ThrowIfNull(containers);
        var ordered = containers.OrderBy(c => c.IsRunning).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        var take = Math.Max(0, max);
        return (ordered.Take(take).ToList(), Math.Max(0, ordered.Count - take));
    }

    /// <summary>
    ///     Side-by-side list: the host of the open stack first, then the others by name; stacks by name; an unreadable host keeps its last
    ///     successful reading; search on the name of the stack or the host (case-insensitive); a host without a retained stack has no row.
    /// </summary>
    public static IReadOnlyList<DockerSideGroup> Side(string datacenterId, int vmId, string current,
        IEnumerable<(DockerHostDto Host, DockerHostReadDto? Read)> hosts, string? search)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        var query = search?.Trim() ?? "";
        var groups = new List<DockerSideGroup>();
        foreach (var (host, read) in hosts)
        {
            var shown = read is { Error: null } ? read : read?.Last;
            if (shown is null)
                continue;
            var here = host.DatacenterId == datacenterId && host.VmId == vmId;
            var hostMatches = query.Length > 0 && host.VmName.Contains(query, StringComparison.OrdinalIgnoreCase);
            var stacks = shown.Stacks
                .Where(s => query.Length == 0 || hostMatches || s.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.Name, StringComparer.Ordinal)
                .Select(s => new DockerSideItem(host.DatacenterId, host.VmId, s.Name, s.State, s.Running, s.Total, here && s.Name == current))
                .ToList();
            if (stacks.Count > 0)
                groups.Add(new DockerSideGroup(host.DatacenterId, host.VmId, host.VmName, stacks));
        }

        return [.. groups.OrderByDescending(g => g.DatacenterId == datacenterId && g.VmId == vmId).ThenBy(g => g.HostName, StringComparer.OrdinalIgnoreCase)];
    }
}
