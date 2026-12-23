using Entities.Models;

namespace Entities.Services;

/// <summary>Where a copy goes: in a site (two sites or more, site rule) or on a node (fewer than 2 sites, per-node rule).</summary>
public enum CephFailureDomain
{
    Node,
    Site
}

/// <summary>Disk (OSD) drawn inside its node.</summary>
public sealed record CephSchemaChip(int Id, string? DeviceClass, long? Total, bool Healthy, int X, int Y, int W, int H);

/// <summary>Drawn node: its disks as dots; <paramref name="NoSite" />: node without a site although others have one.</summary>
public sealed record CephSchemaNode(string Name, string? Zone, bool NoSite, bool NoDisk, bool FailureDomain, int X, int Y, int W, int H, IReadOnlyList<CephSchemaChip> Chips);

/// <summary>Zone of a site (room, rack): a frame around its nodes; <paramref name="Name" /> null: nodes without a zone, no frame.</summary>
public sealed record CephSchemaZone(string? Name, int X, int Y, int W, int H, IReadOnlyList<CephSchemaNode> Nodes);

/// <summary>Drawn site: its zones, its raw capacity, its signals; <paramref name="Name" /> null: "no site" (nodes without a site).</summary>
public sealed record CephSchemaSite(
    string? Name, int X, int Y, int W, int H, IReadOnlyList<CephSchemaZone> Zones, int Nodes, int Disks, long Capacity, bool FailureDomain, bool UnequalCapacity, bool NoDisk);

/// <summary>
///     Marker of a pool copy, in the column of a site (or of a group of nodes without a site); <paramref name="Floating" />: CRUSH chooses where.
/// </summary>
public sealed record CephSchemaMarker(int Column, int X, int Y, bool Floating, bool Missing);

/// <summary>Row of a pool: where its copies go, and what is missing.</summary>
public sealed record CephSchemaPool(
    string Name, string? DeviceClass, int Size, int MinSize, int? PerSite, bool ByZone, int Y, IReadOnlyList<CephSchemaMarker> Markers, bool Short);

/// <summary>What to draw as an alert (the text is written at display time).</summary>
public enum CephSchemaWarningKind
{
    /// <summary>Node without a site although other nodes have one: the site rule would not see it.</summary>
    NodeWithoutSite,

    /// <summary>Site without any disk.</summary>
    SiteWithoutDisks,

    /// <summary>Site that has at most <see cref="CephSchemaLayout.UnequalRatio" /> of the capacity of the largest site.</summary>
    UnequalCapacity,

    /// <summary>Site that does not have enough nodes with disks of the pool's class for its share of the copies.</summary>
    SiteTooFewDisks,

    /// <summary>Pool whose desired copies do not fit in the available nodes and sites.</summary>
    PoolShort
}

/// <summary>Drawn alert: <paramref name="Subject" /> (node, site or pool), <paramref name="Other" /> (site of a pool), needed and found.</summary>
public sealed record CephSchemaWarning(CephSchemaWarningKind Kind, string Subject, string? Other = null, int Needed = 0, int Found = 0);

/// <summary>
///     Full diagram: site boxes, pool rows, alerts; coordinates of an SVG of <paramref name="Width" /> by <paramref name="Height" />.
/// </summary>
public sealed record CephSchema(
    int Width, int Height, CephFailureDomain Domain, bool Spread, int PoolsTop, IReadOnlyList<CephSchemaSite> Sites, IReadOnlyList<CephSchemaPool> Pools,
    IReadOnlyList<CephSchemaWarning> Warnings);

/// <summary>
///     Diagram of the Ceph layout (pure core, tested): same data as the "Ceph sites" dialog (nodes, sites and zones from the
///     current input, <see cref="CephSiteRules.FinalPlaces" />), without calling Proxmox. Sites are large boxes side by side (then
///     "no site"), zones inside, nodes in their zone, disks as dots; below them, one row per replicated pool with one
///     marker per copy in the column of the site that receives it (<see cref="CephSiteRules.Copies" />). Two sites: 4 copies = 2 + 2; 3 copies =
///     one certain per site and one whose site CRUSH chooses. Three sites or more: one per site, or (more sites than copies) CRUSH
///     chooses. Fewer than 2 sites: one copy per node (per-node rule). Alerts are data; their text is written at display time.
/// </summary>
public static class CephSchemaLayout
{
    /// <summary>A site with less than this ratio of the largest one's capacity is called unequal (0.8: 20% less).</summary>
    public const double UnequalRatio = 0.8;

    public const int ChipW = 64;
    public const int ChipH = 34;
    public const int ChipGap = 6;
    public const int ChipsPerRow = 3;
    public const int NodePad = 8;
    public const int NodeHead = 26;
    public const int NodeW = ChipsPerRow * ChipW + (ChipsPerRow - 1) * ChipGap + 2 * NodePad;
    public const int NodeGap = 10;
    public const int ZonePad = 10;
    public const int ZoneHead = 24;
    public const int SitePad = 14;
    public const int SiteHead = 44;
    public const int SiteW = NodeW + 2 * (SitePad + ZonePad);
    public const int SiteGap = 20;
    public const int PoolsHead = 30;
    public const int PoolRowHeight = 56;
    public const int MarkerR = 10;
    public const int MarkerStep = 28;
    public const int Margin = 4;

    /// <summary>Width of a diagram of <paramref name="columns" /> columns (sites, plus "no site").</summary>
    public static int WidthOf(int columns) => 2 * Margin + Math.Max(1, columns) * SiteW + Math.Max(0, columns - 1) * SiteGap;

    /// <summary>What the dialog would show for this input: today's nodes, sites and zones modified by the request, and the pools.</summary>
    public static CephSchema Build(CephSitesRequest request, IReadOnlyList<CephOsdHostDto> hosts, IReadOnlyList<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(pools);
        var nodes = CephSiteRules.Nodes(hosts);
        var final = CephSiteRules.FinalPlaces(request, hosts);
        var siteNames = final.Values.Select(p => p.Site).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var spread = request.SpreadPools && siteNames.Count >= 2;
        var domain = spread ? CephFailureDomain.Site : CephFailureDomain.Node;
        var hasLoose = siteNames.Count > 0 && final.Values.Any(p => p.Site is null);
        // Columns: the sites by name, then "no site" (only if there are such nodes, or if no site exists: a single block of nodes).
        var columns = siteNames.Cast<string?>().ToList();
        if (final.Values.Any(p => p.Site is null))
            columns.Add(null);
        var width = WidthOf(columns.Count);

        var warnings = new List<CephSchemaWarning>();
        var sites = new List<CephSchemaSite>();
        var capacities = new List<long>();
        foreach (var site in columns)
        {
            var members = nodes.Where(n => string.Equals(final[n.Name].Site, site, StringComparison.Ordinal)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
            capacities.Add(members.Sum(n => n.Osds.Sum(o => o.Total ?? 0)));
        }

        var biggest = capacities.Where((_, i) => columns[i] is not null).DefaultIfEmpty(0).Max();
        var column = 0;
        var tallest = 0;
        var built = new List<(string? Name, List<CephSchemaZone> Zones, int Nodes, int Disks, long Capacity, bool Unequal, bool NoDisk, int Height)>();
        foreach (var site in columns)
        {
            var x = Margin + column * (SiteW + SiteGap);
            var members = nodes.Where(n => string.Equals(final[n.Name].Site, site, StringComparison.Ordinal)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
            var y = SiteHead;
            var zones = new List<CephSchemaZone>();
            // Nodes without a zone first (no frame), then each zone by name.
            foreach (var group in members.GroupBy(n => final[n.Name].Zone, StringComparer.Ordinal).OrderBy(g => g.Key is null ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var framed = group.Key is not null;
                var zoneX = x + SitePad;
                var inner = framed ? ZoneHead : 0;
                var nodeBoxes = new List<CephSchemaNode>();
                var ny = y + inner;
                foreach (var node in group)
                {
                    var box = NodeBox(node, group.Key, site is null && siteNames.Count > 0, domain == CephFailureDomain.Node, x + SitePad + ZonePad, ny);
                    nodeBoxes.Add(box);
                    ny += box.H + NodeGap;
                }

                var zoneH = ny - NodeGap - y + (framed ? ZonePad : 0);
                zones.Add(new CephSchemaZone(group.Key, zoneX, y, SiteW - 2 * SitePad, zoneH, nodeBoxes));
                y += zoneH + NodeGap;
            }

            var height = Math.Max(y - NodeGap + SitePad, SiteHead + SitePad + 24);
            tallest = Math.Max(tallest, height);
            var disks = members.Sum(n => n.Osds.Count);
            var capacity = capacities[column];
            var unequal = site is not null && capacity > 0 && biggest > 0 && capacity < biggest * UnequalRatio && siteNames.Count >= 2;
            built.Add((site, zones, members.Count, disks, capacity, unequal, site is not null && disks == 0, height));
            column++;
        }

        for (var i = 0; i < built.Count; i++)
        {
            var b = built[i];
            sites.Add(new CephSchemaSite(b.Name, Margin + i * (SiteW + SiteGap), 0, SiteW, tallest, b.Zones, b.Nodes, b.Disks, b.Capacity, domain == CephFailureDomain.Site && b.Name is not null, b.Unequal, b.NoDisk));
            if (b.NoDisk)
                warnings.Add(new CephSchemaWarning(CephSchemaWarningKind.SiteWithoutDisks, b.Name!));
            if (b.Unequal)
                warnings.Add(new CephSchemaWarning(CephSchemaWarningKind.UnequalCapacity, b.Name!, Needed: (int)Math.Round(100.0 * b.Capacity / biggest)));
        }

        if (hasLoose)
            warnings.AddRange(nodes.Where(n => final[n.Name].Site is null).OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new CephSchemaWarning(CephSchemaWarningKind.NodeWithoutSite, n.Name)));

        var poolsTop = tallest + PoolsHead + 10;
        var rows = new List<CephSchemaPool>();
        var perSite = CephSiteRules.PerSite(siteNames.Count);
        var byZone = spread && CephSiteRules.ByZone(perSite, final.Values);
        var y0 = poolsTop;
        foreach (var pool in pools.Where(p => p.Type != "erasure"))
        {
            var row = PoolRow(pool, request, nodes, final, columns, siteNames.Count, spread, byZone, perSite, y0, warnings);
            rows.Add(row);
            y0 += PoolRowHeight;
        }

        var total = rows.Count == 0 ? tallest : poolsTop + rows.Count * PoolRowHeight;
        return new CephSchema(width, total + Margin, domain, spread, poolsTop, sites, rows, warnings);
    }

    private static CephSchemaNode NodeBox(CephOsdHostDto node, string? zone, bool loose, bool failureDomain, int x, int y)
    {
        var chips = new List<CephSchemaChip>();
        var osds = node.Osds.OrderBy(o => o.Id).ToList();
        for (var i = 0; i < osds.Count; i++)
        {
            var o = osds[i];
            chips.Add(new CephSchemaChip(o.Id, o.DeviceClass, o.Total, o.Up && o.In, x + NodePad + i % ChipsPerRow * (ChipW + ChipGap), y + NodeHead + i / ChipsPerRow * (ChipH + ChipGap), ChipW, ChipH));
        }

        var rowsOfChips = Math.Max(1, (osds.Count + ChipsPerRow - 1) / ChipsPerRow);
        var height = NodeHead + rowsOfChips * (ChipH + ChipGap) - (osds.Count == 0 ? ChipH - 14 : 0) + NodePad - ChipGap;
        return new CephSchemaNode(node.Name, zone, loose, osds.Count == 0, failureDomain, x, y, NodeW, height, chips);
    }

    /// <summary>
    ///     Certain copies and copies whose place CRUSH chooses, per site, for <paramref name="copies" /> copies over <paramref name="sites" /> sites.
    /// </summary>
    internal static (int Sure, int Floating) ShareOfSite(int sites, int copies) =>
        sites == 2 ? (copies == 4 ? (2, 0) : (1, 1)) : copies >= sites ? (1, 0) : (0, 1);

    private static CephSchemaPool PoolRow(
        CephPoolDto pool, CephSitesRequest request, IReadOnlyList<CephOsdHostDto> nodes, IReadOnlyDictionary<string, (string? Site, string? Zone)> final,
        List<string?> columns, int siteCount, bool spread, bool byZone, int? perSite, int y, List<CephSchemaWarning> warnings)
    {
        // Nodes that can hold a copy of the pool: at least one disk of its class (all of them if the pool does not target one).
        bool Carries(CephOsdHostDto n) => n.Osds.Any(o => pool.DeviceClass is null || string.Equals(o.DeviceClass, pool.DeviceClass, StringComparison.Ordinal));
        var markers = new List<CephSchemaMarker>();
        var markerY = y + 34;
        bool shortPool;
        int size;
        int found;
        if (spread)
        {
            (size, _) = CephSiteRules.Copies(siteCount, request.FourCopies, pool.Size, pool.MinSize);
            var (sure, floating) = ShareOfSite(siteCount, size);
            var placeable = 0;
            for (var c = 0; c < columns.Count; c++)
            {
                if (columns[c] is not { } site)
                    continue;
                var available = nodes.Count(n => string.Equals(final[n.Name].Site, site, StringComparison.Ordinal) && Carries(n));
                var x0 = Margin + c * (SiteW + SiteGap) + SitePad + ZonePad + MarkerR;
                for (var i = 0; i < sure + floating; i++)
                {
                    var isFloating = i >= sure;
                    markers.Add(new CephSchemaMarker(c, x0 + i * MarkerStep, markerY, isFloating, !isFloating && i >= available));
                }

                placeable += Math.Min(available, perSite ?? 1);
                if (available < sure)
                    warnings.Add(new CephSchemaWarning(CephSchemaWarningKind.SiteTooFewDisks, pool.Name, site, sure, available));
            }

            shortPool = placeable < size;
            found = placeable;
        }
        else
        {
            // Per-node rule: one copy per node with disks of the class, in display order, up to the pool size.
            size = pool.Size;
            var order = columns.Select((site, c) => (site, c)).SelectMany(sc => nodes.Where(n => string.Equals(final[n.Name].Site, sc.site, StringComparison.Ordinal) && Carries(n))
                .OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => sc.c)).ToList();
            var perColumn = new Dictionary<int, int>();
            foreach (var c in order.Take(size))
                perColumn[c] = perColumn.GetValueOrDefault(c) + 1;
            foreach (var (c, count) in perColumn.OrderBy(p => p.Key))
            {
                var x0 = Margin + c * (SiteW + SiteGap) + SitePad + ZonePad + MarkerR;
                for (var i = 0; i < count; i++)
                    markers.Add(new CephSchemaMarker(c, x0 + i * MarkerStep, markerY, false, false));
            }

            // Copies without a node: empty markers in the first column.
            shortPool = order.Count < size;
            found = order.Count;
            for (var i = order.Count; i < size && columns.Count > 0 && i < order.Count + 6; i++)
                markers.Add(new CephSchemaMarker(0, Margin + SitePad + ZonePad + MarkerR + (perColumn.GetValueOrDefault(0) + i - order.Count) * MarkerStep, markerY, false, true));
        }

        if (shortPool)
            warnings.Add(new CephSchemaWarning(CephSchemaWarningKind.PoolShort, pool.Name, Needed: size, Found: found));
        return new CephSchemaPool(pool.Name, pool.DeviceClass, size, Math.Min(pool.MinSize, size), spread ? perSite : null, byZone, y, markers, shortPool);
    }
}
