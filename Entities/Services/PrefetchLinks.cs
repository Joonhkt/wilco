using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Links of a page to a resource page (VM "/datacenters/{dc}/vms/{vmid}", datacenter "/datacenters/{dc}", node
///     "/datacenters/{dc}/nodes/{nœud}") translated into read-ahead targets; any other link is ignored.
/// </summary>
public static class PrefetchLinks
{
    public static IReadOnlyList<PrefetchTarget> Parse(IEnumerable<string>? paths, int max)
    {
        List<PrefetchTarget> targets = [];
        foreach (var path in paths ?? [])
        {
            if (targets.Count >= Math.Max(0, max))
                break;
            if (Parse(path) is { } target && !targets.Contains(target))
                targets.Add(target);
        }

        return targets;
    }

    public static PrefetchTarget? Parse(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var cut = path.IndexOfAny(['?', '#']);
        var segments = (cut >= 0 ? path[..cut] : path).Trim('/').Split('/');
        if (segments.Length < 2 || segments[0] != "datacenters" || segments[1].Length == 0)
            return null;
        var datacenter = Uri.UnescapeDataString(segments[1]);
        return segments.Length switch
        {
            2 => new PrefetchTarget(datacenter),
            4 when segments[2] == "vms" && int.TryParse(segments[3], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) && vmId > 0 =>
                new PrefetchTarget(datacenter, vmId),
            4 when segments[2] == "nodes" && segments[3].Length > 0 => new PrefetchTarget(datacenter, null, Uri.UnescapeDataString(segments[3])),
            _ => null
        };
    }
}
