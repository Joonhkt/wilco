using System.Globalization;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Cluster configuration (pure core, tested): nodes of an HA group or rule in Proxmox format, rates in MB/s ⇄ KiB/s, migration
///     networks present on the nodes.
/// </summary>
public static class ClusterConfigRules
{
    /// <summary>KiB/s per displayed MB/s (1 MiB = 1024 KiB, like the Proxmox interface).</summary>
    public const long KibPerMegabyte = 1024;

    /// <summary>"pve1:2,pve2:1,pve3": from highest to lowest priority, priority 0 not written (Proxmox uses it by default).</summary>
    public static string NodesText(IEnumerable<HaNodePriorityDto> nodes) =>
        string.Join(',', nodes.OrderByDescending(n => n.Priority).ThenBy(n => n.Node, StringComparer.Ordinal)
            .Select(n => n.Priority == 0 ? n.Node : $"{n.Node}:{n.Priority.ToString(CultureInfo.InvariantCulture)}"));

    /// <summary>MB/s entered → KiB/s written (null or ≤ 0: no limit).</summary>
    public static long? ToKib(decimal? megabytes) =>
        // Capped to what a long can hold: a huge input no longer throws an OverflowException (500).
        megabytes is > 0 ? (long)Math.Round(Math.Min(megabytes.Value, long.MaxValue / KibPerMegabyte) * KibPerMegabyte, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    ///     KiB/s to write: the value read (<paramref name="readKib" />) if the displayed field has not changed (rounding to one decimal neither
    ///     modifies nor erases it), otherwise the converted input.
    /// </summary>
    public static long? ToKib(decimal? megabytes, long? readKib) => megabytes == ToMegabytes(readKib) ? readKib is > 0 ? readKib : null : ToKib(megabytes);

    /// <summary>
    ///     Acceptable input for a rate in MB/s: empty (no limit) or a number from 0.1 to 10,240 ("-5", "0", "abc", "99999999999999": no).
    ///     Without this rule, the refused input was read as "no limit" and the save appeared to succeed.
    /// </summary>
    public static bool ValidLimitText(string? text) =>
        string.IsNullOrWhiteSpace(text)
        || (TryParseLimit(text) is { } megabytes && megabytes >= 0.1m && megabytes <= ProxmoxValidator.MaxBwlimitKib / KibPerMegabyte);

    /// <summary>Rate entered in MB/s: "1,5" same as "1.5" (the comma is never a thousands separator: "1,5" used to give 15); null otherwise.</summary>
    public static decimal? TryParseLimit(string? text) =>
        decimal.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var megabytes) ? megabytes : null;

    /// <summary>KiB/s read → MB/s displayed (rounded to one decimal).</summary>
    public static decimal? ToMegabytes(long? kib) => kib is > 0 ? Math.Round((decimal)kib.Value / KibPerMegabyte, 1) : null;

    /// <summary>
    ///     Networks (CIDR) in which every online node has an address: the choices for the migration network. <paramref name="addresses" />: per node,
    ///     its addresses in CIDR form ("10.0.199.11/24").
    /// </summary>
    public static IReadOnlyList<string> CommonNetworks(IReadOnlyDictionary<string, IReadOnlyList<string>> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Count == 0)
            return [];
        var sets = addresses.Values.Select(list => list.Select(NetworkAddress.NetworkOf).OfType<string>().ToHashSet(StringComparer.Ordinal)).ToList();
        return sets.Skip(1).Aggregate(sets[0], (common, next) => common.Intersect(next, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal))
            .Where(n => !n.EndsWith("/32", StringComparison.Ordinal) && !n.EndsWith("/128", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Nodes that have no address in <paramref name="network" /> (empty: it is present everywhere).</summary>
    public static IReadOnlyList<string> NodesWithout(string network, IReadOnlyDictionary<string, IReadOnlyList<string>> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return addresses.Where(a => !a.Value.Any(cidr => NetworkAddress.Contains(network, cidr.Split('/')[0])))
            .Select(a => a.Key)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
