namespace Entities.Services;

/// <summary>A link of the links diagram: start and end boxes (keys), columns and height (at the center of the boxes) of each end.</summary>
public sealed record LinkSegment(string From, string To, int FromColumn, int ToColumn, double FromY, double ToY);

/// <summary>
///     Color of the links of the diagram (Reports › Services › Links), pure core: two links that cross never carry the same color as long as
///     the palette allows it, so that one knows where each one goes. Two links cross if their column intervals overlap and if
///     the order of their heights is reversed between the start and the end of the overlap (heights linearly interpolated along each link).
/// </summary>
public static class LinkColorRules
{
    /// <summary>Number of link colors defined in <c>proxmox.css</c> (<c>--lkv-c0</c> to <c>--lkv-c7</c>).</summary>
    public const int PaletteSize = 8;

    private const double Epsilon = 1e-6;

    /// <summary>Color index (0 to <paramref name="palette" /> - 1) of each link, by (start, end); same input, same colors.</summary>
    public static IReadOnlyDictionary<(string From, string To), int> Assign(IReadOnlyList<LinkSegment> links, int palette = PaletteSize)
    {
        ArgumentNullException.ThrowIfNull(links);
        palette = Math.Max(1, palette);
        var ordered = links
            .GroupBy(l => (l.From, l.To))
            .Select(g => g.First())
            .OrderBy(l => l.FromColumn)
            .ThenBy(l => l.FromY)
            .ThenBy(l => l.ToColumn)
            .ThenBy(l => l.ToY)
            .ThenBy(l => l.From, StringComparer.Ordinal)
            .ThenBy(l => l.To, StringComparer.Ordinal)
            .ToList();
        var colors = new Dictionary<(string From, string To), int>();
        foreach (var link in ordered)
        {
            var used = new int[palette];
            foreach (var other in ordered)
            {
                if (!ReferenceEquals(other, link) && colors.TryGetValue((other.From, other.To), out var c) && Cross(link, other))
                    used[c]++;
            }

            // The links of a same start box preferably keep the same color, as long as nobody crosses it.
            var sibling = ordered
                .Where(o => o.From == link.From && colors.ContainsKey((o.From, o.To)))
                .Select(o => colors[(o.From, o.To)])
                .Where(c => used[c] == 0)
                .Select(c => (int?)c)
                .FirstOrDefault();
            if (sibling is { } same)
            {
                colors[(link.From, link.To)] = same;
                continue;
            }

            // Smallest free index; palette used up: the one that the fewest crossed links already carry.
            var best = 0;
            for (var c = 1; c < palette; c++)
            {
                if (used[c] < used[best])
                    best = c;
            }

            colors[(link.From, link.To)] = best;
        }

        return colors;
    }

    /// <summary>Do the two links cross? (overlap of at least one column, order of the heights reversed between its two edges)</summary>
    public static bool Cross(LinkSegment a, LinkSegment b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.ToColumn <= a.FromColumn || b.ToColumn <= b.FromColumn)
            return false;
        double start = Math.Max(a.FromColumn, b.FromColumn), end = Math.Min(a.ToColumn, b.ToColumn);
        if (end - start < Epsilon)
            return false;
        var first = At(a, start) - At(b, start);
        var last = At(a, end) - At(b, end);
        return (first > Epsilon && last < -Epsilon) || (first < -Epsilon && last > Epsilon);
    }

    private static double At(LinkSegment link, double column) =>
        link.FromY + (link.ToY - link.FromY) * (column - link.FromColumn) / (link.ToColumn - link.FromColumn);
}
