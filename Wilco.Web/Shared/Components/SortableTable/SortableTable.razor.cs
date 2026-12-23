using Wilco.Services;
using System.Globalization;
using Entities.Localization;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Wilco.Shared.Components.SortableTable;

/// <summary>
///     Common table of the wilco pages. The page passes it its rows and three templates (headers, row, empty list); the table sorts
///     when a header is clicked, splits into collapsible blocks if the page asks for it, exports to CSV what it shows and, with
///     <see cref="FitColumns" />, hides columns when there is not enough width.
///     <para>
///         The order of the rows is computed once then kept: it is only redone if the collection received is no longer the same, if
///         <see cref="RefreshKey" /> has changed, or if the sort has changed.
///     </para>
/// </summary>
public sealed partial class SortableTable<TItem> : IAsyncDisposable
{
    // ── Rows and templates ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Rows to show, in any order: the table arranges them itself.</summary>
    [Parameter, EditorRequired]
    public IEnumerable<TItem> Items { get; set; } = [];

    /// <summary>Cells of a row (the &lt;tr&gt; is put by the table).</summary>
    [Parameter, EditorRequired]
    public RenderFragment<TItem> RowTemplate { get; set; } = null!;

    /// <summary>
    ///     Rows attached to a row (complete &lt;tr&gt; elements), drawn right below it whatever the sort: the Docker containers under the
    ///     VM that carries them, in the Inventory. Not in virtualized mode.
    /// </summary>
    [Parameter]
    public RenderFragment<TItem>? ChildRowsTemplate { get; set; }

    /// <summary>Column headers, written with the <see cref="SortContext" /> received.</summary>
    [Parameter, EditorRequired]
    public RenderFragment<SortContext> HeaderTemplate { get; set; } = null!;

    /// <summary>Content of the single row of an empty list.</summary>
    [Parameter]
    public RenderFragment? EmptyTemplate { get; set; }

    /// <summary>Classes added to the &lt;table&gt;.</summary>
    [Parameter]
    public string? CssClass { get; set; }

    /// <summary>Classes added to the frame around the table.</summary>
    [Parameter]
    public string? ContainerCssClass { get; set; }

    /// <summary>Classes specific to a row (state, severity…).</summary>
    [Parameter]
    public Func<TItem, string>? RowCssClass { get; set; }

    /// <summary>Number of columns, for the cells that span the whole width (empty list, header of a block).</summary>
    [Parameter]
    public int ColumnCount { get; set; }

    /// <summary>Only draws the visible rows (long lists with rows of equal height); no effect on a grouped list.</summary>
    [Parameter]
    public bool UseVirtualization { get; set; }

    /// <summary>Changes value to have the same rows sorted again (update received live, for example).</summary>
    [Parameter]
    public int RefreshKey { get; set; }

    // ── Tri ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Column sorted on opening, in the form "title_rank" ("Nom_0").</summary>
    [Parameter]
    public string? DefaultSortColumn { get; set; }

    /// <summary>Sort direction on opening: true for descending.</summary>
    [Parameter]
    public bool DefaultSortDescending { get; set; }

    /// <summary>
    ///     Title (without rank) of a column with several sorts (<see cref="SortContext.ModesHeader" />) to sort right on opening, with its sort no.
    ///     <see cref="DefaultSortMode" />; the direction comes from that sort. Takes precedence over <see cref="DefaultSortColumn" />.
    /// </summary>
    [Parameter]
    public string? DefaultSortTitle { get; set; }

    /// <summary>No. of the sort of <see cref="DefaultSortTitle" /> (0 if nothing is said).</summary>
    [Parameter]
    public int DefaultSortMode { get; set; }

    /// <summary>Rows kept at the top whatever the sort (running tasks, for example).</summary>
    [Parameter]
    public Func<TItem, bool>? PinnedFirst { get; set; }

    /// <summary>Notifies the page after each sort change made by a click.</summary>
    [Parameter]
    public EventCallback SortChanged { get; set; }

    // ── Clics ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Click on a row; the rows then look clickable.</summary>
    [Parameter]
    public EventCallback<TItem> OnRowClick { get; set; }

    /// <summary>Right-click on a row: the browser menu is then replaced by the page's menu.</summary>
    [Parameter]
    public EventCallback<(TItem Item, MouseEventArgs Mouse)> OnRowContextMenu { get; set; }

    /// <summary>Right-click on the header of a block.</summary>
    [Parameter]
    public EventCallback<(TableGroup<TItem> Group, MouseEventArgs Mouse)> OnGroupContextMenu { get; set; }

    // ── Bar above the table and export ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Name of the CSV file; when given, it brings up the export button (rows shown, in screen order).</summary>
    [Parameter]
    public string? ExportFileName { get; set; }

    /// <summary>List paginated by the API: reads all the rows of the result for the export (without it, only the loaded rows are included).</summary>
    [Parameter]
    public Func<Task<IReadOnlyList<TItem>?>>? ExportAllAsync { get; set; }

    /// <summary>Buttons and filters of the page, placed before the export.</summary>
    [Parameter]
    public RenderFragment? Toolbar { get; set; }

    // ── Blocs repliables ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Splitting into collapsible blocks; null for a plain list.</summary>
    [Parameter]
    public TableGrouping<TItem>? Grouping { get; set; }

    /// <summary>Content of the header of a block, after the arrow (by default: its title and its number of rows).</summary>
    [Parameter]
    public RenderFragment<TableGroup<TItem>>? GroupHeaderTemplate { get; set; }

    /// <summary>
    ///     Cell of a block header placed under the first column (a checkbox that checks the whole block); the arrow and
    ///     <see cref="GroupHeaderTemplate" /> then go into the following columns.
    /// </summary>
    [Parameter]
    public RenderFragment<TableGroup<TItem>>? GroupLeadTemplate { get; set; }

    // ── Columns that tighten up ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    ///     Columns that adapt to the width: no line wrapping in cells, the least useful columns
    ///     (<see cref="FitColumn.HideRank" />) are hidden when room is lacking, a "Columns" button lets you choose those to keep (choice
    ///     remembered in the browser, per person) and a "…" at the end of the headers brings a hidden column back in place of the last
    ///     visible one. One entry per shown header (<c>sort.Header</c>, not <c>ExportOnly</c>), in order. Without this list, nothing changes.
    /// </summary>
    [Parameter]
    public IReadOnlyList<FitColumn>? FitColumns { get; set; }

    /// <summary>Name under which the column choice is stored ("jobs", "taches"); without it, the choice does not outlive the page.</summary>
    [Parameter]
    public string? FitId { get; set; }

    [Inject]
    private IJSRuntime _Js { get; set; } = null!;

    [Inject]
    private AuthenticationStateProvider _Auth { get; set; } = null!;

    // ── Sort state ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Current sort: column ("title_rank"), direction, and no. of the sort for a column that has several.</summary>
    private readonly record struct SortChoice(string? Column, bool Descending, int Mode);

    /// <summary>What was used for the last sorting: if it has not changed, the kept order still holds.</summary>
    private readonly record struct Ranked(SortChoice Sort, IEnumerable<TItem> Source, int Key);

    private SortChoice _Sort;
    private Ranked? _RankedFor;
    private string? _TitleToSortFirst;
    private List<TItem> _Rows = [];

    // Sort keys, multiple sorts and export columns, learned while drawing the headers.
    private readonly Dictionary<string, Func<TItem, object?>> _KeyOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<TableSortMode<TItem>>> _ModesOf = new(StringComparer.Ordinal);
    private readonly SortedDictionary<int, CsvColumn<TItem>> _CsvColumns = new();

    private List<CsvColumn<TItem>> CsvColumns => [.. _CsvColumns.Values];

    private bool _IsGrouped => Grouping?.IsActive() == true;

    /// <summary>
    ///     Blocks formed from the sorted rows. A grouped table is never virtualized: the block headers would break the equal
    ///     row height that virtualization needs.
    /// </summary>
    private IReadOnlyList<TableGroup<TItem>> _Groups => _IsGrouped ? Grouping!.Build(_Rows) : [];

    protected override void OnInitialized()
    {
        _Sort = new SortChoice(DefaultSortColumn, DefaultSortDescending, 0);
        _TitleToSortFirst = DefaultSortTitle;
    }

    protected override void OnParametersSet()
    {
        SyncFit();
        if (_RankedFor is not { } done || done.Sort != _Sort || done.Key != RefreshKey || !ReferenceEquals(done.Source, Items))
            Rank();
    }

    private void Rank()
    {
        _Rows = Arrange(Items);
        _RankedFor = new Ranked(_Sort, Items, RefreshKey);
    }

    private List<TItem> Arrange(IEnumerable<TItem> rows)
    {
        if (_Sort.Column is not { Length: > 0 } column || !_KeyOf.TryGetValue(column, out var key))
            return [.. rows];
        if (_ModesOf.TryGetValue(column, out var modes) && _Sort.Mode < modes.Count)
            key = modes[_Sort.Mode].Key;
        return TableSort.Sort(rows, key, _Sort.Descending, PinnedFirst);
    }

    /// <summary>
    ///     No. of the current sort on a column with several sorts (<see cref="SortContext.ModesHeader" />), or -1 if the table is not sorted by
    ///     it: the page can match its cells to the chosen sort.
    /// </summary>
    public int SortModeOf(string title) =>
        _Sort.Column is { } column && _ModesOf.ContainsKey(column) && column.StartsWith(title + "_", StringComparison.Ordinal) ? _Sort.Mode : -1;

    /// <summary>
    ///     Goes back to the opening sort. The page calls it when it changes its sortable columns: a column that has disappeared must no longer decide
    ///     the order.
    /// </summary>
    public void ResetSort()
    {
        _Sort = new SortChoice(DefaultSortColumn, DefaultSortDescending, 0);
        Rank();
    }

    /// <summary>Click on a sortable header: same column, the direction is reversed (or we move to the next sort); other column, we start over.</summary>
    private async Task SortByAsync(string column)
    {
        if (!_KeyOf.ContainsKey(column))
            return;

        if (_ModesOf.TryGetValue(column, out var modes))
        {
            var mode = TableSortCycle.Next(column, _Sort.Column, _Sort.Mode, modes.Count);
            _Sort = new SortChoice(column, modes[mode].Descending, mode);
        }
        else
            _Sort = new SortChoice(column, _Sort.Column == column && !_Sort.Descending, 0);

        Rank();
        if (SortChanged.HasDelegate)
            await SortChanged.InvokeAsync();
    }

    /// <summary>A column introduces itself by drawing its header: what sorts it, its multiple sorts, its value in the export.</summary>
    private void Declare(string column, int rank, string title, Func<TItem, object?>? sortKey, Func<TItem, object?>? export,
        IReadOnlyList<TableSortMode<TItem>>? modes)
    {
        var learned = false;
        if (sortKey is not null)
        {
            learned = !_KeyOf.ContainsKey(column);
            _KeyOf[column] = sortKey;
        }

        if ((export ?? sortKey) is { } csvValue && !string.IsNullOrWhiteSpace(title))
            _CsvColumns[rank] = new CsvColumn<TItem>(Text.T(title), csvValue);
        if (modes is { Count: > 0 })
        {
            _ModesOf[column] = modes;
            if (_TitleToSortFirst is not null && title == _TitleToSortFirst)
            {
                // The rank of the column is only known here, when its header is drawn: the opening sort is applied and we redraw once.
                _TitleToSortFirst = null;
                var mode = Math.Clamp(DefaultSortMode, 0, modes.Count - 1);
                _Sort = new SortChoice(column, modes[mode].Descending, mode);
                learned = true;
                _ = InvokeAsync(StateHasChanged);
            }
        }

        // The key of the sort column only exists at this render: the rows already loaded are sorted right away, not at the next parameter change.
        if (learned && _Sort.Column == column)
            Rank();
    }

    // ── Export ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    ///     CSV of what the screen shows: filtered rows, in sort order, block after block when the table is grouped. Used by the export button
    ///     of the table as well as by the one a page places elsewhere.
    /// </summary>
    public string BuildCsv() => CsvExport.Build(_IsGrouped ? _Groups.SelectMany(g => g.Items) : _Rows, CsvColumns);

    /// <summary>
    ///     CSV of the whole result of a list paginated by the API, with the columns and sort of the screen; null when reading a page
    ///     failed (no truncated file).
    /// </summary>
    public async Task<string?> BuildCsvAllAsync()
    {
        var everything = ExportAllAsync is null ? Items : await ExportAllAsync();
        return everything is null ? null : CsvExport.Build(Arrange(everything), CsvColumns);
    }

    // ── Rows and blocks ─────────────────────────────────────────────────────────────────────────────────────────────

    private string RowClasses(TItem item)
    {
        var own = RowCssClass?.Invoke(item);
        return OnRowClick.HasDelegate ? string.IsNullOrEmpty(own) ? "clickable-row" : "clickable-row " + own : own ?? "";
    }

    /// <summary>Width, in columns, of a cell that spans the whole row.</summary>
    private int FullSpan => Math.Max(ColumnCount, 1);

    private Task RowClickedAsync(TItem item) => OnRowClick.HasDelegate ? OnRowClick.InvokeAsync(item) : Task.CompletedTask;

    private Task RowMenuAsync(TItem item, MouseEventArgs mouse) =>
        OnRowContextMenu.HasDelegate ? OnRowContextMenu.InvokeAsync((item, mouse)) : Task.CompletedTask;

    private Task GroupMenuAsync(TableGroup<TItem> group, MouseEventArgs mouse) =>
        OnGroupContextMenu.HasDelegate ? OnGroupContextMenu.InvokeAsync((group, mouse)) : Task.CompletedTask;

    private bool IsFolded(string value) => Grouping?.IsCollapsed(value) == true;

    private void Fold(string value) => Grouping?.Toggle(value);

    // ── Columns that tighten up ─────────────────────────────────────────────────────────────────────────────────────

    private enum FitPop { None, Chooser, More }

    private ColumnFitState? _Fit;
    private ElementReference _Container;
    private DotNetObjectReference<FitCallback>? _FitCallback;
    private FitPop _Pop;
    private double _PopX;
    private double _PopY;
    private string? _FitKey;
    private bool _FitStarted;
    private bool _FitDisposed;

    private string FitCssClass => _Fit is null ? "" : "fit " + string.Join(' ', _Fit.Layout.HiddenPositions.Order().Select(p => $"fit-hide-{p}"));

    private string? FitStyle => _Fit is null ? null : string.Create(CultureInfo.InvariantCulture, $"min-width: {_Fit.Layout.MinWidth}px");

    private void SyncFit()
    {
        if (FitColumns is null)
        {
            _Fit = null;
            return;
        }

        if (_Fit is not null && _Fit.Matches(FitColumns))
            return;

        // Other columns ("Target" absent from a VM page): the stored choice will be reread, the width already measured stays.
        var width = _Fit?.Width ?? 0;
        _Fit = new ColumnFitState(FitColumns);
        _Fit.SetWidth(width);
        _FitStarted = false;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_Fit is null || _FitStarted || _FitDisposed)
            return;
        _FitStarted = true;
        try
        {
            var user = (await _Auth.GetAuthenticationStateAsync()).User;
            var who = user.FindFirst("preferred_username")?.Value ?? user.Identity?.Name ?? "";
            _FitKey = FitId is null ? null : $"wilco.colonnes.{who}.{FitId}";
            if (_FitKey is not null)
                _Fit.Restore(await _Js.InvokeAsync<string?>("tableFit.load", _FitKey));
            _FitCallback ??= DotNetObjectReference.Create(new FitCallback(WidthChangedAsync));
            await _Js.TryVoidAsync("tableFit.observe", _Container, _FitCallback);
            StateHasChanged();
        }
        catch (Exception e) when (e is JSDisconnectedException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Circuit closed or static rendering: all the columns stay.
        }
    }

    private async Task WidthChangedAsync(int width)
    {
        if (_Fit is not null && _Fit.SetWidth(width))
            await InvokeAsync(StateHasChanged);
    }

    private void OpenPop(FitPop pop, MouseEventArgs e)
    {
        _Pop = _Pop == pop ? FitPop.None : pop;
        _PopX = e.ClientX;
        _PopY = e.ClientY;
    }

    private void ClosePop() => _Pop = FitPop.None;

    private async Task ToggleAsync(string title)
    {
        _Fit?.Toggle(title);
        await StoreAsync();
    }

    private async Task ResetAsync()
    {
        _Fit?.Reset();
        _Pop = FitPop.None;
        await StoreAsync();
    }

    private void Pin(string title)
    {
        _Fit?.Pin(title);
        _Pop = FitPop.None;
    }

    private async Task StoreAsync()
    {
        if (_Fit is null || _FitKey is null || _FitDisposed)
            return;
        try
        {
            await _Js.TryVoidAsync("tableFit.save", _FitKey, _Fit.Stored);
        }
        catch (Exception e) when (e is JSDisconnectedException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Browser gone: the choice only holds for the page.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _FitDisposed = true;
        if (_FitStarted)
        {
            try
            {
                await _Js.TryVoidAsync("tableFit.stop", _Container);
            }
            catch (Exception e) when (e is JSDisconnectedException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // The page is already gone: nothing to undo.
            }
        }

        _FitCallback?.Dispose();
    }

    /// <summary>Receives from the browser the new width of the list (table-fit.js).</summary>
    private sealed class FitCallback(Func<int, Task> onWidth)
    {
        [JSInvokable]
        public Task WidthChanged(int width) => onWidth(width);
    }

    // ── Headers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    ///     Handed to the header template at each render: each call describes a column, in order, and renders its header cell. The rank
    ///     of the call becomes the rank of the column; with the title, it forms the "title_rank" identifier targeted by <see cref="DefaultSortColumn" />.
    /// </summary>
    public sealed class SortContext
    {
        private readonly SortableTable<TItem> _Table;
        private readonly SortChoice _Shown;
        private int _Rank;

        internal SortContext(SortableTable<TItem> table)
        {
            _Table = table;
            _Shown = table._Sort;
        }

        /// <summary>Header of a column, sortable if <paramref name="sortBy" /> is given.</summary>
        /// <param name="title">Title in French, translated on screen; it is also the title of the column in the CSV and the base of its identifier.</param>
        /// <param name="sortBy">Sort key; failing <paramref name="export" />, it is also the value written to the CSV.</param>
        /// <param name="style">Style of the header cell.</param>
        /// <param name="export">Value written to the CSV when the sort key cannot be read as is (ratio, composite key).</param>
        public RenderFragment Header(string title, Func<TItem, object?>? sortBy = null, string? style = null, Func<TItem, object?>? export = null) =>
            Column(title, sortBy, style, export, modes: null);

        /// <summary>Header of a column that is not sortable.</summary>
        public RenderFragment Header(string title, string? style) => Header(title, null, style);

        /// <summary>
        ///     Column that sorts in several ways, in turn (CPU and RAM of the Inventory: allocated, used, 24 h peak): each click
        ///     moves to the next way, then comes back to the first. The icon of the current way follows the title, its name is in the tooltip. Without
        ///     <paramref name="export" />, the CSV takes the key of the first way.
        /// </summary>
        public RenderFragment ModesHeader(string title, IReadOnlyList<TableSortMode<TItem>> modes, string? style = null, Func<TItem, object?>? export = null) =>
            Column(title, modes[0].Key, style, export, modes);

        /// <summary>
        ///     Column present only in the CSV (the grouping criterion, already readable at the top of each block). With
        ///     <paramref name="sortable" />, it can also be used as the opening sort, without a visible header.
        /// </summary>
        public RenderFragment ExportOnly(string title, Func<TItem, object?> export, bool sortable = false)
        {
            var rank = _Rank++;
            _Table.Declare(Id(title, rank), rank, title, sortable ? export : null, export, null);
            return static _ => { };
        }

        private static string Id(string title, int rank) => string.Create(CultureInfo.InvariantCulture, $"{title}_{rank}");

        private RenderFragment Column(string title, Func<TItem, object?>? sortKey, string? style, Func<TItem, object?>? export,
            IReadOnlyList<TableSortMode<TItem>>? modes)
        {
            var rank = _Rank++;
            var id = Id(title, rank);
            _Table.Declare(id, rank, title, sortKey, export, modes);

            var sortable = sortKey is not null;
            var active = _Shown.Column == id;
            var mode = active && modes is not null && _Shown.Mode < modes.Count ? modes[_Shown.Mode] : null;
            var hostsMore = _Table._Fit?.IsMoreHost(title) == true;
            var css = (sortable, hostsMore) switch
            {
                (true, true) => "sortable fit-host",
                (true, false) => "sortable",
                (false, true) => "fit-host",
                _ => null
            };

            return builder =>
            {
                builder.OpenElement(0, "th");
                if (css is not null)
                    builder.AddAttribute(1, "class", css);
                if (!string.IsNullOrEmpty(style))
                    builder.AddAttribute(2, "style", style);
                if (sortable)
                    AddSortAttributes(builder, id, title, active, modes, mode);

                builder.AddContent(10, Text.T(title));
                if (sortable)
                    AddSortIcons(builder, active, mode);
                if (hostsMore)
                    AddFoldedButton(builder);
                builder.CloseElement();
            };
        }

        private void AddSortAttributes(RenderTreeBuilder builder, string id, string title, bool active, IReadOnlyList<TableSortMode<TItem>>? modes,
            TableSortMode<TItem>? mode)
        {
            builder.AddAttribute(3, "onclick", EventCallback.Factory.Create(_Table, () => _Table.SortByAsync(id)));
            builder.AddAttribute(4, "role", "columnheader");
            if (modes is not null)
            {
                var hint = Text.T("Clic : changer de tri");
                var tip = mode is null ? hint : $"{Text.T(title)} : {Text.T(mode.Label)}. {hint}";
                builder.AddAttribute(5, "title", tip);
                builder.AddAttribute(6, "aria-label", tip);
            }

            if (active)
                builder.AddAttribute(7, "aria-sort", _Shown.Descending ? "descending" : "ascending");
        }

        private void AddSortIcons(RenderTreeBuilder builder, bool active, TableSortMode<TItem>? mode)
        {
            if (mode?.Icon is { } icon)
            {
                // Current way of sorting (allocated, used, peak): the icon alone here, its name is in the tooltip of the header.
                builder.OpenElement(11, "i");
                builder.AddAttribute(12, "class", $"bi {icon} sort-mode-icon");
                builder.AddAttribute(13, "aria-hidden", "true");
                builder.CloseElement();
            }

            // Arrow always present (hidden outside the sorted column): the title does not move when the sort changes column.
            var arrow = !active ? "bi-caret-up-fill sort-icon-hidden" : _Shown.Descending ? "bi-caret-down-fill" : "bi-caret-up-fill";
            builder.OpenElement(14, "i");
            builder.AddAttribute(15, "class", $"bi {arrow} sort-icon");
            builder.AddAttribute(16, "aria-hidden", "true");
            builder.CloseElement();
        }

        /// <summary>"…" at the end of the headers: the columns hidden for lack of room, one of which can take the place of the last visible one.</summary>
        private void AddFoldedButton(RenderTreeBuilder builder)
        {
            var label = Text.T("Colonnes cachées faute de place");
            builder.OpenElement(17, "button");
            builder.AddAttribute(18, "type", "button");
            builder.AddAttribute(19, "class", "fit-more");
            builder.AddAttribute(20, "title", label);
            builder.AddAttribute(21, "aria-label", label);
            builder.AddAttribute(22, "aria-haspopup", "menu");
            builder.AddAttribute(23, "onclick", EventCallback.Factory.Create<MouseEventArgs>(_Table, e => _Table.OpenPop(FitPop.More, e)));
            builder.AddEventStopPropagationAttribute(24, "onclick", true);
            builder.OpenElement(25, "i");
            builder.AddAttribute(26, "class", "bi bi-three-dots");
            builder.AddAttribute(27, "aria-hidden", "true");
            builder.CloseElement();
            builder.CloseElement();
        }
    }
}
