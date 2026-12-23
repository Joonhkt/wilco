namespace Entities.Services;

/// <summary>
///     Column of a large table that shrinks (<see cref="ColumnFit.Layout" />). <paramref name="Title" /> is the French header as
///     <c>sort.Header</c> writes it (it serves as identifier, the same string in both languages). <paramref name="Width" /> in px; the name
///     column (<paramref name="HideRank" /> = 0) takes what is left, its width is then the space kept for it, and it is never hidden.
///     <paramref name="HideRank" />: hiding order when space runs short, 1 = hidden first. <paramref name="Locked" />: button
///     column (rank 0), always shown at its width and cannot be unticked.
/// </summary>
public sealed record FitColumn(string Title, int Width, int HideRank, bool Locked = false)
{
    /// <summary>Name column: always shown, it takes the remaining width.</summary>
    public bool IsFlex => HideRank == 0 && !Locked;

    /// <summary>Column that is never hidden (name, buttons): neither for lack of space, nor by choice.</summary>
    public bool IsKept => HideRank == 0;
}

/// <summary>
///     Columns a table shows at a given width. <paramref name="HiddenPositions" />: ranks (1 = first) of all the columns
///     not shown, whether unticked or hidden for lack of space; <paramref name="Folded" />: only those hidden for lack of space
///     (ticked by the person), the most useful first: this is the list of the "…" button.
/// </summary>
public sealed record ColumnLayout(
    IReadOnlyList<string> Shown,
    IReadOnlyList<string> Folded,
    IReadOnlySet<int> HiddenPositions,
    int LastShownPosition,
    int MinWidth);

/// <summary>
///     Column choice of a table, remembered per person: unticked columns, column brought back with "…", list width. Pure core,
///     tested; the <c>SortableTable</c> component keeps it up to date and stores it in the browser (<see cref="Stored" />).
/// </summary>
public sealed class ColumnFitState(IReadOnlyList<FitColumn> columns)
{
    private readonly HashSet<string> _Off = [];
    private ColumnLayout? _Layout;
    private int _Width;
    private string? _Pinned;

    public IReadOnlyList<FitColumn> Columns { get; } = columns;

    /// <summary>Columns the person can untick (all except the name column).</summary>
    public IEnumerable<FitColumn> Choosable => Columns.Where(c => !c.IsKept);

    /// <summary>At least one column unticked: "Show all" has something to do.</summary>
    public bool AnyOff => _Off.Count > 0;

    /// <summary>Known list width (px), 0 before the first measurement.</summary>
    public int Width => _Width;

    public bool IsOff(string title) => _Off.Contains(title);

    public ColumnLayout Layout => _Layout ??= ColumnFit.Layout(Columns, _Off, _Pinned, _Width);

    /// <summary>Same columns (titles, widths, ranks): the table then keeps its state from one render to the next.</summary>
    public bool Matches(IReadOnlyList<FitColumn> other) => Columns.SequenceEqual(other);

    /// <summary>List width (px) read in the browser; true if the layout changes.</summary>
    public bool SetWidth(int width)
    {
        if (width == _Width)
            return false;
        var before = Layout;
        _Width = width;
        _Layout = null;
        return !Same(before, Layout);
    }

    /// <summary>Ticks or unticks a column (never the name one); bringing it back with "…" is then forgotten.</summary>
    public void Toggle(string title)
    {
        if (Columns.All(c => c.Title != title || c.IsKept))
            return;
        if (!_Off.Remove(title))
            _Off.Add(title);
        _Pinned = null;
        _Layout = null;
    }

    /// <summary>Show everything again.</summary>
    public void Reset()
    {
        _Off.Clear();
        _Pinned = null;
        _Layout = null;
    }

    /// <summary>Choice in "…": the hidden column is shown in place of the last visible column.</summary>
    public void Pin(string title)
    {
        _Pinned = title;
        _Layout = null;
    }

    /// <summary>Unticked columns, to store in the browser (empty: everything is shown). The column brought back with "…" is not remembered.</summary>
    public string Stored => ColumnFit.Serialize(Columns, _Off);

    /// <summary>Reads back what was stored (unknown or damaged value: ignored).</summary>
    public void Restore(string? stored)
    {
        _Off.Clear();
        foreach (var title in ColumnFit.ParseOff(stored, Columns))
            _Off.Add(title);
        _Layout = null;
    }

    /// <summary>The column whose header carries the "…" button: the last column shown, if some remain hidden for lack of space.</summary>
    public bool IsMoreHost(string title) =>
        Layout.Folded.Count > 0 && Layout.LastShownPosition > 0 && Columns[Layout.LastShownPosition - 1].Title == title;

    private static bool Same(ColumnLayout a, ColumnLayout b) => a.Shown.SequenceEqual(b.Shown) && a.Folded.SequenceEqual(b.Folded);
}
