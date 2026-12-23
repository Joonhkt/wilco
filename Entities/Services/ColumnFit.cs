using System.Globalization;

namespace Entities.Services;

/// <summary>Column that a table hides at medium width: its position (1 = first), its width (px).</summary>
public sealed record FoldingColumn(int Position, int Width);

/// <summary>
///     Fixed-layout table where the name takes what is left: at medium width, secondary columns are hidden one after
///     the other so that the name keeps its space, rather than scrolling the table sideways (inventory, Docker). Pure core, tested.
/// </summary>
public static class ColumnFit
{
    /// <summary>Margin: table border and vertical scrollbar of its list.</summary>
    public const int Slack = 12;

    /// <summary>
    ///     List width below which each column is hidden, in order: all fixed columns and the name fit above
    ///     the first one; below the next one, the previous column is already hidden.
    /// </summary>
    /// <param name="fixedSum">Sum of the fixed-width columns (all shown).</param>
    /// <param name="nameMin">Space kept for the name.</param>
    /// <param name="folding">Columns hidden one by one, the first one first.</param>
    public static IReadOnlyList<(FoldingColumn Column, int HiddenBelow)> Thresholds(int fixedSum, int nameMin, IReadOnlyList<FoldingColumn> folding)
    {
        ArgumentNullException.ThrowIfNull(folding);
        var result = new List<(FoldingColumn, int)>();
        var needed = fixedSum + nameMin + Slack;
        foreach (var column in folding)
        {
            result.Add((column, needed));
            needed -= column.Width;
        }

        return result;
    }

    /// <summary>Minimum table width, with all foldable columns hidden (below it, the table scrolls sideways: phone).</summary>
    public static int MinWidth(int fixedSum, int nameMin, IReadOnlyList<FoldingColumn> folding)
    {
        ArgumentNullException.ThrowIfNull(folding);
        return fixedSum - folding.Sum(c => c.Width) + nameMin;
    }

    /// <summary>Separator of the titles stored in the browser ("Outil|Durée").</summary>
    private const char StoredSeparator = '|';

    /// <summary>
    ///     Columns shown for a list of <paramref name="listWidth" /> px (0: unknown width, everything is shown). Unticked columns
    ///     (<paramref name="off" />) are never shown; if space runs short, ticked columns are hidden by <see cref="FitColumn.HideRank" />
    ///     (the name column stays, with its minimum space, as do the button columns, <see cref="Slack" /> included as for tables folded by stylesheet).
    ///     <paramref name="pinned" />: hidden column that the person brings back with "…", it takes the place of the last visible column.
    /// </summary>
    public static ColumnLayout Layout(IReadOnlyList<FitColumn> columns, IReadOnlySet<string>? off, string? pinned, int listWidth)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var wanted = columns.Where(c => c.IsKept || off is null || !off.Contains(c.Title)).ToList();
        var shown = Fold(wanted, null, listWidth);
        if (listWidth > 0 && wanted.FirstOrDefault(c => c.Title == pinned && !c.IsKept) is { } back && !shown.Contains(back))
        {
            var basis = shown.ToList();
            if (basis.LastOrDefault(c => !c.IsKept) is { } replaced)
                basis.Remove(replaced);
            basis.Add(back);
            shown = Fold([.. columns.Where(basis.Contains)], back, listWidth);
        }

        var folded = wanted.Where(c => !shown.Contains(c)).OrderByDescending(c => c.HideRank).Select(c => c.Title).ToList();
        var hidden = columns.Select((c, i) => (c, Position: i + 1)).Where(t => !shown.Contains(t.c)).Select(t => t.Position).ToHashSet();
        var last = columns.Select((c, i) => (c, Position: i + 1)).LastOrDefault(t => shown.Contains(t.c)).Position;
        return new ColumnLayout([.. shown.Select(c => c.Title)], folded, hidden, last, shown.Sum(c => c.Width));
    }

    /// <summary>Hides, one by one, the ticked column with the lowest rank as long as the table does not fit; <paramref name="keep" /> is never hidden.</summary>
    private static List<FitColumn> Fold(IReadOnlyList<FitColumn> columns, FitColumn? keep, int listWidth)
    {
        var shown = columns.ToList();
        while (listWidth > 0 && shown.Sum(c => c.Width) + Slack > listWidth
               && shown.Where(c => !c.IsKept && c != keep).MinBy(c => c.HideRank) is { } cut)
            shown.Remove(cut);
        return shown;
    }

    /// <summary>Titles of the unticked columns, as <see cref="Serialize" /> stores them: those no longer in the table, or the name one, are ignored.</summary>
    public static IReadOnlyList<string> ParseOff(string? stored, IReadOnlyList<FitColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (string.IsNullOrWhiteSpace(stored))
            return [];
        var known = columns.Where(c => !c.IsKept).Select(c => c.Title).ToHashSet();
        return [.. stored.Split(StoredSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(known.Contains).Distinct()];
    }

    /// <summary>Unticked columns, in table order ("Outil|Durée").</summary>
    public static string Serialize(IReadOnlyList<FitColumn> columns, IReadOnlySet<string> off)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(off);
        return string.Join(StoredSeparator, columns.Where(c => off.Contains(c.Title)).Select(c => c.Title));
    }

    /// <summary>Header style of a column ("width:130px"); nothing for the name column, which takes what is left.</summary>
    public static string Style(IReadOnlyList<FitColumn> columns, string title)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var column = columns.First(c => c.Title == title);
        return column.IsFlex ? "" : string.Create(CultureInfo.InvariantCulture, $"width:{column.Width}px");
    }

    /// <summary>CSS rule of a hidden column ("@container inv (max-width: 1051.98px)"), as it must appear in the stylesheet.</summary>
    public static string Query(string container, int hiddenBelow) =>
        string.Create(CultureInfo.InvariantCulture, $"@container {container} (max-width: {hiddenBelow - 0.02:0.##}px)");
}
