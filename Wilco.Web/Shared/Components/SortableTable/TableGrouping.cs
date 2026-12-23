namespace Wilco.Shared.Components.SortableTable;

/// <summary>A block of the grouped table: the rows that have the same value for the chosen criterion.</summary>
/// <param name="Value">Value of the criterion; used as the key of the block, including to know whether it is collapsed.</param>
/// <param name="Label">Title shown at the top of the block (the value alone may be empty or not very telling).</param>
/// <param name="Items">Rows of the block, in the order received.</param>
public sealed record TableGroup<TItem>(string Value, string Label, IReadOnlyList<TItem> Items);

/// <summary>
///     What the page entrusts to the table to display it in collapsible blocks. The page stays in charge of the criterion and of the collapsed
///     blocks: they must hold when sorting or filtering, whereas the table only draws.
/// </summary>
public sealed class TableGrouping<TItem>
{
    /// <summary>
    ///     Should we group right now? Read at each render: when the person chooses "None", the object stays in place but returns false, and the
    ///     table goes back to plain rows (otherwise an empty list of blocks would pass for a table without rows).
    /// </summary>
    public required Func<bool> IsActive { get; init; }

    /// <summary>Forms the blocks from the already sorted rows, in the order in which they are displayed.</summary>
    public required Func<IEnumerable<TItem>, IReadOnlyList<TableGroup<TItem>>> Build { get; init; }

    /// <summary>True if the block of this value is collapsed.</summary>
    public required Func<string, bool> IsCollapsed { get; init; }

    /// <summary>Collapses or expands the block of this value.</summary>
    public required Action<string> Toggle { get; init; }
}
