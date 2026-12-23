using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Links between sites of the Network report (pure core, tested): one link per declared tunnel (colour of its state), and one link per pair of
///     datacenters whose hops have been recorded (latency to the gateway opposite): "direct" if there are tunnels, "ping"
///     otherwise. Links with problems first.
/// </summary>
public static class NetworkSiteLinks
{
    /// <summary>Prefix of the identifier of a site that is only the endpoint of a tunnel.</summary>
    public const string ExternalPrefix = "tunnel:";

    /// <summary>Datacenters of the report, then the tunnel endpoints that are not among them.</summary>
    public static IReadOnlyList<SiteDto> Sites(NetworkReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var external = report.Tunnels
            .SelectMany(t => new[] { (t.DatacenterA, Label: t.EndpointALabel), (t.DatacenterB, Label: t.EndpointBLabel) })
            .Where(e => e.Item1 is null && !string.IsNullOrWhiteSpace(e.Label))
            .Select(e => new SiteDto(ExternalPrefix + e.Label, e.Label, true))
            .DistinctBy(s => s.Id);
        return [.. report.Sites.Select(s => new SiteDto(s.Id, s.Name, false)), .. external];
    }

    /// <summary>
    ///     Endpoint (entered address) of a tunnel that is this external site, null if the site is not an external endpoint of it: both
    ///     endpoints of a tunnel between two external sites are each tested.
    /// </summary>
    public static string? ExternalEnd(NetworkTunnelDto tunnel, string siteId)
    {
        ArgumentNullException.ThrowIfNull(tunnel);
        if (tunnel.DatacenterA is null && ExternalPrefix + tunnel.EndpointALabel == siteId)
            return tunnel.Record.EndpointA;
        return tunnel.DatacenterB is null && ExternalPrefix + tunnel.EndpointBLabel == siteId ? tunnel.Record.EndpointB : null;
    }

    public static IReadOnlyList<SiteLinkDto> Build(NetworkReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var links = new List<SiteLinkDto>();
        foreach (var tunnel in report.Tunnels)
        {
            var a = tunnel.DatacenterA ?? ExternalPrefix + tunnel.EndpointALabel;
            var b = tunnel.DatacenterB ?? ExternalPrefix + tunnel.EndpointBLabel;
            if (a == b)
                continue;
            links.Add(new SiteLinkDto(a, b, SiteLinkKind.Vpn, State(tunnel.Status), null, tunnel.Record.Name, tunnel.StatusDetail));
        }

        var kind = report.Tunnels.Count == 0 ? SiteLinkKind.Ping : SiteLinkKind.Direct;
        var ids = report.Sites.Select(s => s.Id).ToList();
        for (var i = 0; i < ids.Count; i++)
        {
            for (var j = i + 1; j < ids.Count; j++)
            {
                var (a, b) = (ids[i], ids[j]);
                var routes = report.Routes.Where(r => r.Target.Kind == NetworkRouteTargetKind.Gateway
                                                      && ((r.FromId == a && r.Target.DatacenterId == b) || (r.FromId == b && r.Target.DatacenterId == a)))
                    .ToList();
                if (routes.Count == 0)
                    continue;
                var best = routes.Where(r => r.ReachedBy > 0).OrderBy(r => r.Ms ?? double.MaxValue).FirstOrDefault();
                links.Add(best is null
                    ? new SiteLinkDto(a, b, kind, SiteLinkState.Down, null, null, routes[0].Target.Ip)
                    : new SiteLinkDto(a, b, kind, SiteLinkState.Up, best.Ms, null, best.Target.Ip));
            }
        }

        return [.. links.OrderBy(l => l.State).ThenBy(l => l.Kind)];
    }

    /// <summary>
    ///     Position of the labels of parallel links drawn between two sites (axis dx, dy; lines spaced by <paramref name="shift" />), relative
    ///     to the middle of the link: <c>Along</c> along the axis, <c>Across</c> across it. Two neighbouring labels (widths
    ///     <paramref name="widths" />, height <paramref name="height" />) never overlap: each on its own line, spaced along
    ///     the link; if the visible link between the two sites (<paramref name="room" /> on each side of the middle) is too short, side by
    ///     side across.
    /// </summary>
    public static IReadOnlyList<(double Along, double Across)> LabelPlacements(double dx, double dy, IReadOnlyList<double> widths, double shift, double room,
        double height = 24, double gap = 4)
    {
        ArgumentNullException.ThrowIfNull(widths);
        var count = widths.Count;
        var length = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
        var (ux, uy) = (Math.Abs(dx / length), Math.Abs(dy / length));
        var along = Spread(ux, uy, widths, shift, height, gap);
        var reach = along.Select((o, i) => Math.Abs(o) + widths[i] / 2 * ux + height / 2 * uy).DefaultIfEmpty().Max();
        if (count < 2 || reach <= room)
            return [.. along.Select((o, i) => (o, (i - (count - 1) / 2.0) * shift))];
        // Across, the perpendicular axis (−dy, dx): its components are those of the axis, swapped.
        return [.. Spread(uy, ux, widths, 0, height, gap).Select(o => (0.0, o))];
    }

    /// <summary>
    ///     Spread of the sites diagram: factor applied to the radii of the ellipse (1 = by default) so that no
    ///     frame touches another (margin <paramref name="margin" />) and each link keeps, between its two sites, the room for its
    ///     widest label. <paramref name="boxes" />: centre of each site at spread 1, relative to the centre of the diagram, and
    ///     size of its frame; <paramref name="links" />: indexes of the two sites and width of the label. Capped at <paramref name="max" />.
    /// </summary>
    public static double LayoutScale(IReadOnlyList<(double X, double Y, double W, double H)> boxes, IReadOnlyList<(int A, int B, double Label)> links,
        double margin = 16, double max = 4)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(links);
        var scale = 1.0;
        while (scale < max && !Fits(boxes, links, scale, margin))
            scale = Math.Min(max, scale * 1.08);
        return scale;
    }

    private static bool Fits(IReadOnlyList<(double X, double Y, double W, double H)> boxes, IReadOnlyList<(int A, int B, double Label)> links, double scale,
        double margin)
    {
        for (var i = 0; i < boxes.Count; i++)
        for (var j = i + 1; j < boxes.Count; j++)
        {
            var (a, b) = (boxes[i], boxes[j]);
            if (Math.Abs((a.X - b.X) * scale) < (a.W + b.W) / 2 + margin && Math.Abs((a.Y - b.Y) * scale) < (a.H + b.H) / 2 + margin)
                return false;
        }

        foreach (var (from, to, label) in links)
        {
            if (from < 0 || to < 0 || from >= boxes.Count || to >= boxes.Count)
                continue;
            var (a, b) = (boxes[from], boxes[to]);
            var (dx, dy) = ((b.X - a.X) * scale, (b.Y - a.Y) * scale);
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6)
                return false;
            var (ux, uy) = (Math.Abs(dx) / length, Math.Abs(dy) / length);
            // Visible part of the link: its length minus what the two frames hide of it; the label (24 high) fits in it with a little air.
            var hidden = Edge(a.W, a.H, ux, uy) + Edge(b.W, b.H, ux, uy);
            if (length - hidden < label * ux + 24 * uy + margin)
                return false;
        }

        return true;
    }

    /// <summary>Distance from the centre of a frame to its edge in the direction (ux, uy).</summary>
    private static double Edge(double w, double h, double ux, double uy) =>
        Math.Min(ux < 1e-6 ? double.PositiveInfinity : w / 2 / ux, uy < 1e-6 ? double.PositiveInfinity : h / 2 / uy);

    /// <summary>
    ///     Positions centred on 0 along a direction (absolute components ax, ay): each label separated from the previous one in height
    ///     or width, counting the <paramref name="shift" /> gap that offsets them across and can bring them closer.
    /// </summary>
    private static double[] Spread(double ax, double ay, IReadOnlyList<double> widths, double shift, double height, double gap)
    {
        var offsets = new double[widths.Count];
        for (var i = 1; i < widths.Count; i++)
        {
            var vertical = ay < 1e-6 ? double.PositiveInfinity : (height + gap + shift * ax) / ay;
            var horizontal = ax < 1e-6 ? double.PositiveInfinity : ((widths[i - 1] + widths[i]) / 2 + gap + shift * ay) / ax;
            offsets[i] = offsets[i - 1] + Math.Min(vertical, horizontal);
        }

        var middle = offsets.Length == 0 ? 0 : offsets[^1] / 2;
        return [.. offsets.Select(o => o - middle)];
    }

    /// <summary>Links that touch this site.</summary>
    public static IEnumerable<SiteLinkDto> Of(IEnumerable<SiteLinkDto> links, string siteId) => links.Where(l => l.FromId == siteId || l.ToId == siteId);

    private static SiteLinkState State(NetworkTunnelStatus status) => status switch
    {
        NetworkTunnelStatus.Up => SiteLinkState.Up,
        NetworkTunnelStatus.Connecting => SiteLinkState.Negotiating,
        NetworkTunnelStatus.Down or NetworkTunnelStatus.Absent => SiteLinkState.Down,
        _ => SiteLinkState.Unknown
    };
}
