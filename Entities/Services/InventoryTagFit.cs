namespace Entities.Services;

/// <summary>
///     Tags of an inventory row that fit in the column (pure core, tested): the first ones as long as they fit, the others
///     summed up as "+N" (the list on hover). The width of a tag is estimated from its length: 0.75 rem badge, like the CSS.
/// </summary>
public static class InventoryTagFit
{
    /// <summary>Usable width of the Tags column (px), cell without its inner margins.</summary>
    public const double ColumnWidth = 140;

    // Badge: ~6.6 px per character at 0.75 rem, 2 × 0.6 rem of inner margin and 0.25 rem of gap; "+N": ~30 px.
    private const double CharWidth = 6.6;
    private const double TagChrome = 19.2 + 4;
    private const double MoreWidth = 30;

    /// <summary>Estimated width of a tag badge (px).</summary>
    public static double Width(string tag) => (tag ?? "").Length * CharWidth + TagChrome;

    /// <summary>Tags shown and tags summed up as "+N"; at least one tag shown when there are any.</summary>
    public static (IReadOnlyList<string> Shown, IReadOnlyList<string> Hidden) Split(IReadOnlyList<string> tags, double width = ColumnWidth)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Sum(Width) <= width)
            return (tags, []);

        // Some remain to be hidden: the room for the "+N" is removed first.
        var budget = width - MoreWidth;
        var shown = 0;
        var used = 0.0;
        while (shown < tags.Count && used + Width(tags[shown]) <= budget)
            used += Width(tags[shown++]);

        shown = Math.Max(shown, 1);
        return ([.. tags.Take(shown)], [.. tags.Skip(shown)]);
    }
}
