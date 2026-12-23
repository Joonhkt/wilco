namespace Entities.Services;

/// <summary>Sorting of a table (pure core, tested): pinned rows first whatever the direction, then the chosen column.</summary>
public static class TableSort
{
    /// <param name="items">Rows.</param>
    /// <param name="key">Value of the sorted column.</param>
    /// <param name="descending">Sort direction.</param>
    /// <param name="pinned">Rows always at the top (running tasks), or null.</param>
    public static List<T> Sort<T>(IEnumerable<T> items, Func<T, object?> key, bool descending, Func<T, bool>? pinned = null)
    {
        if (pinned is null)
            return descending ? [.. items.OrderByDescending(key)] : [.. items.OrderBy(key)];
        var first = items.OrderByDescending(pinned);
        return descending ? [.. first.ThenByDescending(key)] : [.. first.ThenBy(key)];
    }
}

/// <summary>One sort of a column with several sorts: short label (translated on display), key and direction.</summary>
public sealed record TableSortMode<T>(string Label, Func<T, object?> Key, bool Descending, string? Icon = null);

/// <summary>Cycle of the sorts of a column (pure core, tested): each click moves to the next one, then back to the first.</summary>
public static class TableSortCycle
{
    /// <param name="column">Clicked column.</param>
    /// <param name="currentColumn">Column already sorted, or null.</param>
    /// <param name="currentMode">Current mode of the sorted column.</param>
    /// <param name="count">Number of modes of the clicked column.</param>
    public static int Next(string column, string? currentColumn, int currentMode, int count) =>
        count <= 0 || column != currentColumn ? 0 : (currentMode + 1) % count;
}
