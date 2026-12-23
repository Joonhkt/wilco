using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Wilco.Services;

namespace Wilco.Shared.Components;

/// <summary>What the menu shows at a given moment: the visible options (after search) and whether a search is in progress.</summary>
public sealed record SelectView<TValue>(IReadOnlyList<SelectOption<TValue>> Shown, bool Searching);

/// <summary>
///     Common base of the drop-down lists: a button, and a menu laid over the page (wwwroot/js/select-menu.js) with search,
///     an optional "All" row, rows to check or to choose, keyboard. It keeps no selection: the page holds it, through
///     <see cref="IsChecked" /> and the callbacks.
/// </summary>
public sealed partial class SelectMenu<TValue> : IAsyncDisposable
{
    private static int _Counter;

    private readonly string _Key = "select-" + Interlocked.Increment(ref _Counter).ToString(CultureInfo.InvariantCulture);
    private ElementReference _Button;
    private ElementReference _Layer;
    private ElementReference _Menu;
    private ElementReference _List;
    private ElementReference _SearchBox;
    private DotNetObjectReference<SelectMenu<TValue>>? _Self;
    private bool _Open;
    private bool _JustOpened;
    private bool _HasSearch;
    private string _Query = "";
    private int _Active = -1;

    // ------------------------------------------------------------------ Contenu

    [Parameter] public IReadOnlyList<SelectOption<TValue>> Options { get; set; } = [];

    /// <summary>Checkboxes, menu left open on each click; otherwise a click chooses and closes.</summary>
    [Parameter] public bool Multiple { get; set; }

    [Parameter] public Func<TValue, bool> IsChecked { get; set; } = _ => false;

    [Parameter] public EventCallback<TValue> OnChoose { get; set; }

    /// <summary>Text of the "All" row at the top of the list; null: no "All" row.</summary>
    [Parameter] public Func<SelectView<TValue>, string>? AllText { get; set; }

    [Parameter] public Func<SelectView<TValue>, CheckState>? AllStateOf { get; set; }

    [Parameter] public EventCallback<SelectView<TValue>> OnAll { get; set; }

    /// <summary>"Clear" enabled in the menu footer (greyed out otherwise).</summary>
    [Parameter] public bool CanClear { get; set; }

    /// <summary>Removes everything that is checked; without it, no "Clear" button in the footer.</summary>
    [Parameter] public EventCallback OnClear { get; set; }

    /// <summary>Menu footer: the state of the selection ("No filter", "2 values checked"); null: no footer.</summary>
    [Parameter] public string? Foot { get; set; }

    /// <summary>Two actions at the top of the menu, "Check all" and "Uncheck all", on the displayed values (choice lists).</summary>
    [Parameter] public EventCallback<SelectView<TValue>> OnCheckAll { get; set; }

    [Parameter] public EventCallback<SelectView<TValue>> OnUncheckAll { get; set; }

    [Parameter] public bool? Searchable { get; set; }

    [Parameter] public bool ShowCounts { get; set; }

    // ------------------------------------------------------------------ Bouton

    [Parameter] public string Text { get; set; } = "";

    [Parameter] public string? Tip { get; set; }

    [Parameter] public string? Icon { get; set; }

    /// <summary>Number badge next to the text (number of checked values of a compact filter).</summary>
    [Parameter] public int? Count { get; set; }

    /// <summary>Filter applied: highlighted button.</summary>
    [Parameter] public bool Highlight { get; set; }

    /// <summary>Placeholder text (nothing chosen): written dimmed.</summary>
    [Parameter] public bool Dim { get; set; }

    /// <summary>Look of a form field (full width) rather than of a filter pill.</summary>
    [Parameter] public bool Field { get; set; }

    [Parameter] public bool Disabled { get; set; }

    [Parameter] public string? Id { get; set; }

    [Parameter] public string? AriaLabel { get; set; }

    [Parameter] public string? CssClass { get; set; }

    // ------------------------------------------------------------------ Rows

    private string ListId => _Key + "-list";

    private bool Searching => _HasSearch && !string.IsNullOrWhiteSpace(_Query);

    // Options set apart first (followed by a line), then the others, filtered by the search.
    private IReadOnlyList<SelectOption<TValue>> Shown
    {
        get
        {
            var found = Searching ? SelectionRules.Search(Options, _Query) : Options;
            return [.. found.Where(o => o.Apart), .. found.Where(o => !o.Apart)];
        }
    }

    private SelectView<TValue> View(IReadOnlyList<SelectOption<TValue>> shown) => new(shown, Searching);

    private bool HasAllRow => Multiple && AllText is not null;

    // Row no. 0 = "All" when it exists; the options follow.
    private int Offset => HasAllRow ? 1 : 0;

    private string RowId(int row) => $"{_Key}-r{row}";

    private string? ActiveId => _Active >= 0 ? RowId(_Active) : null;

    private IReadOnlyList<bool> Choosable(IReadOnlyList<SelectOption<TValue>> shown) =>
        [.. Enumerable.Repeat(true, Offset), .. shown.Select(o => !o.Disabled)];

    private static string CheckIcon(CheckState state) => state switch
    {
        CheckState.Checked => "bi-check-square-fill",
        CheckState.Indeterminate => "bi-dash-square-fill",
        _ => "bi-square"
    };

    // ------------------------------------------------------------------ Ouvrir, fermer

    private async Task ToggleAsync()
    {
        if (_Open)
            await CloseAsync(focusButton: true);
        else
            await OpenAsync();
    }

    private async Task OpenAsync()
    {
        if (Disabled || _Open)
            return;
        var threshold = await _Settings.GetIntegerAsync(ListSettings.SearchThreshold);
        _HasSearch = Searchable ?? SelectionRules.ShowsSearch(Options.Count, (int)Math.Clamp(threshold, 0, int.MaxValue));
        _Query = "";
        var shown = Shown;
        var firstChecked = shown.ToList().FindIndex(o => !o.Disabled && IsChecked(o.Value));
        _Active = firstChecked >= 0 ? firstChecked + Offset : SelectionRules.Move(-1, Choosable(shown), "Home");
        _Open = true;
        _JustOpened = true;
    }

    private async Task CloseAsync(bool focusButton)
    {
        if (!_Open)
            return;
        _Open = false;
        await _Js.TryVoidAsync("selectMenu.close", _Key);
        if (focusButton)
        {
            try
            {
                await _Button.FocusAsync(preventScroll: true);
            }
            catch (JSException)
            {
                // Button already removed from the page.
            }
        }
    }

    /// <summary>The script has already closed the menu (Tab) and moved the focus: it only remains to forget it.</summary>
    [JSInvokable]
    public void CloseFromScript()
    {
        if (!_Open)
            return;
        _Open = false;
        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_Open)
            return;
        if (_JustOpened)
        {
            _JustOpened = false;
            _Self ??= DotNetObjectReference.Create(this);
            object? search = _HasSearch ? _SearchBox : null;
            await _Js.TryVoidAsync("selectMenu.open", _Key, _Layer, _Menu, _Button, _List, search, _Self, ActiveId);
        }
        else
        {
            await _Js.TryVoidAsync("selectMenu.update", _Key, ActiveId);
        }
    }

    // ------------------------------------------------------------------ Choisir

    private async Task PickAsync(int row)
    {
        var shown = Shown;
        if (row < 0 || row >= shown.Count + Offset)
            return;
        _Active = row;
        if (row < Offset)
        {
            await OnAll.InvokeAsync(View(shown));
            return;
        }

        var option = shown[row - Offset];
        if (option.Disabled)
            return;
        await OnChoose.InvokeAsync(option.Value);
        if (!Multiple)
            await CloseAsync(focusButton: true);
    }

    private async Task ClearAsync() => await OnClear.InvokeAsync();

    private void SearchChanged(ChangeEventArgs e)
    {
        _Query = e.Value as string ?? "";
        _Active = SelectionRules.Move(-1, Choosable(Shown), "Home");
    }

    // ------------------------------------------------------------------ Clavier

    private async Task ButtonKeyAsync(KeyboardEventArgs e)
    {
        if (!_Open && e.Key is "ArrowDown" or "ArrowUp")
            await OpenAsync();
    }

    private Task SearchKeyAsync(KeyboardEventArgs e) => KeyAsync(e.Key, inSearch: true);

    private Task ListKeyAsync(KeyboardEventArgs e) => KeyAsync(e.Key, inSearch: false);

    private async Task KeyAsync(string key, bool inSearch)
    {
        switch (key)
        {
            case "Escape":
                await CloseAsync(focusButton: true);
                break;
            case "Enter":
                await PickAsync(_Active);
                break;
            case " " when !inSearch:
                await PickAsync(_Active);
                break;
            case "ArrowDown" or "ArrowUp":
            case "Home" or "End" when !inSearch:
                _Active = SelectionRules.Move(_Active, Choosable(Shown), key);
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_Open)
        {
            _Open = false;
            await _Js.TryVoidAsync("selectMenu.close", _Key);
        }

        _Self?.Dispose();
    }
}
