using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>State of a three-state checkbox ("All" row of a checklist).</summary>
public enum CheckState
{
    Unchecked,
    Indeterminate,
    Checked
}

/// <summary>
///     Pure rules of the drop-down lists (<c>MultiSelect</c>, <c>SingleSelect</c>): button text, search, keyboard, ticking and
///     unticking, counters, and filtering of a page's items.
/// </summary>
/// <remarks>
///     Checkbox filter: an empty set means "no filter", never "no result"; when all the offered values end up
///     ticked, the set becomes empty again (a single way to say "all"). Choice list (<c>Choice</c>): the set is the chosen
///     value itself, empty = nothing chosen.
/// </remarks>
public static class SelectionRules
{
    // ------------------------------------------------------------------ Textes

    /// <summary>Button text of a filter: the criterion alone (or "All…"), the single value, or "n of total".</summary>
    public static string Summary<TValue>(string label, string? allLabel, IReadOnlyList<SelectOption<TValue>> options, IReadOnlySet<TValue> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        switch (selected.Count)
        {
            case 0:
                return allLabel ?? label;
            case 1:
                return string.Format(CultureInfo.CurrentCulture, Messages.Listes_Summary_One, label, LabelOf(options, selected.First()));
            default:
                var offered = WithRetained(options, selected).Count;
                return string.Format(CultureInfo.CurrentCulture, Messages.Listes_Summary_Several, label, selected.Count, offered);
        }
    }

    /// <summary>Labels of the selected values, in menu order, separated by commas; null without a filter.</summary>
    public static string? SelectedLabels<TValue>(IReadOnlyList<SelectOption<TValue>> options, IReadOnlySet<TValue> selected) where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (selected.Count == 0)
            return null;
        var names = WithRetained(options, selected).Where(o => selected.Contains(o.Value)).Select(DisplayLabel);
        return string.Join(", ", names);
    }

    /// <summary>Label of a value: that of its option, otherwise the value itself (or "not set" if it is empty).</summary>
    public static string LabelOf<TValue>(IReadOnlyList<SelectOption<TValue>> options, TValue value)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var option in options)
        {
            if (EqualityComparer<TValue>.Default.Equals(option.Value, value))
                return DisplayLabel(option);
        }

        return ValueText(value);
    }

    /// <summary>Displayed label of an option: a blank label reads "not set".</summary>
    public static string DisplayLabel<TValue>(SelectOption<TValue> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return string.IsNullOrWhiteSpace(option.Label) ? Messages.Listes_EmptyValue : option.Label;
    }

    /// <summary>Raw value written for a human; null or blank: "not set".</summary>
    public static string ValueText<TValue>(TValue value)
    {
        var text = value switch
        {
            null => null,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
        return string.IsNullOrWhiteSpace(text) ? Messages.Listes_EmptyValue : text;
    }

    // ------------------------------------------------------------------ Options

    /// <summary>
    ///     Appends the selected values that no option offers anymore, so that they stay visible and can be unticked; counter at
    ///     zero if the list has counters. Nothing to add: the original list.
    /// </summary>
    public static IReadOnlyList<SelectOption<TValue>> WithRetained<TValue>(IReadOnlyList<SelectOption<TValue>> options, IEnumerable<TValue> retained)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(retained);
        var offered = new HashSet<TValue>(options.Select(o => o.Value));
        var missing = retained.Where(v => !offered.Contains(v)).Distinct().ToList();
        if (missing.Count == 0)
            return options;

        int? zero = options.Any(o => o.Count.HasValue) ? 0 : null;
        var extra = missing
            .Select(v => new SelectOption<TValue>(v, v?.ToString() ?? "") { Count = zero })
            .OrderBy(o => o.Label, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase));
        return [.. options, .. extra];
    }

    /// <summary>Options whose label, detail or raw value contain each searched word (ignoring case and accents).</summary>
    public static IReadOnlyList<SelectOption<TValue>> Search<TValue>(IReadOnlyList<SelectOption<TValue>> options, string? text)
    {
        ArgumentNullException.ThrowIfNull(options);
        var words = TextFold.Fold(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return options;

        return [.. options.Where(o =>
        {
            var haystack = TextFold.Fold($"{o.Label} {o.Hint} {o.Value}");
            return words.All(w => haystack.Contains(w, StringComparison.Ordinal));
        })];
    }

    /// <summary>The menu search appears above the configured threshold; a zero or negative threshold shows it as soon as there is a value.</summary>
    public static bool ShowsSearch(int optionCount, int threshold) => threshold <= 0 ? optionCount > 0 : optionCount > threshold;

    /// <summary>
    ///     Distinct values offered once each, sorted by label according to the language (accents in their place); label = the value
    ///     or the given text.
    /// </summary>
    public static IReadOnlyList<SelectOption<TValue>> FromValues<TValue>(IEnumerable<TValue> values, Func<TValue, string>? label = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var name = label ?? (v => v?.ToString() ?? "");
        return [.. values
            .Distinct()
            .Select(v => new SelectOption<TValue>(v, name(v)))
            .OrderBy(o => o.Label, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase))];
    }

    /// <summary>Counter of each option: number of items that carry its value (each item counted once), zero included.</summary>
    public static IReadOnlyList<SelectOption<TValue>> WithCounts<TItem, TValue>(IReadOnlyList<SelectOption<TValue>> options, IEnumerable<TItem> counted,
        Func<TItem, IEnumerable<TValue>> valuesOf) where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(counted);
        ArgumentNullException.ThrowIfNull(valuesOf);
        var tally = new Dictionary<TValue, int>();
        foreach (var item in counted)
        {
            foreach (var value in valuesOf(item).Distinct())
                tally[value] = tally.GetValueOrDefault(value) + 1;
        }

        return [.. options.Select(o => o with { Count = tally.GetValueOrDefault(o.Value) })];
    }

    // ------------------------------------------------------------------ Checkbox filter

    /// <summary>
    ///     "All" box: without a search, ticked as long as no filter is set; during a search, it tells whether the values found
    ///     (selectable ones) are all, some or none ticked.
    /// </summary>
    public static CheckState AllState<TValue>(IReadOnlySet<TValue> selected, IReadOnlyList<SelectOption<TValue>> visible, bool searching)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!searching)
            return selected.Count == 0 ? CheckState.Checked : CheckState.Indeterminate;

        var found = Choosable(visible).ToList();
        var hits = found.Count(selected.Contains);
        if (hits == 0)
            return CheckState.Unchecked;
        return hits == found.Count ? CheckState.Checked : CheckState.Indeterminate;
    }

    /// <summary>
    ///     Click on "All": without a search, removes the filter; during a search, ticks the values found, or unticks them if they
    ///     were already all ticked.
    /// </summary>
    public static IReadOnlySet<TValue> ToggleAll<TValue>(IReadOnlySet<TValue> selected, IReadOnlyList<SelectOption<TValue>> visible,
        IReadOnlyList<SelectOption<TValue>> options, bool searching, bool keepAll = false)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!searching)
            return new HashSet<TValue>();

        var next = new HashSet<TValue>(selected);
        if (AllState(selected, visible, searching: true) == CheckState.Checked)
            next.ExceptWith(Choosable(visible));
        else
            next.UnionWith(Choosable(visible));
        return Collapse(next, options, keepAll);
    }

    /// <summary>
    ///     Ticks or unticks a value; if all the selectable values end up ticked, no more filter, except with
    ///     <paramref name="keepAll" /> (a filter with a single value that must be able to filter).
    /// </summary>
    public static IReadOnlySet<TValue> Toggle<TValue>(IReadOnlySet<TValue> selected, TValue value, IReadOnlyList<SelectOption<TValue>> options, bool keepAll = false)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var next = Flip(selected, value);
        return Collapse(next, options, keepAll);
    }

    // ------------------------------------------------------------------ Choice list

    /// <summary>Ticks or unticks a value of a choice list: never back to "all".</summary>
    public static IReadOnlySet<TValue> ToggleChoice<TValue>(IReadOnlySet<TValue> selected, TValue value)
    {
        ArgumentNullException.ThrowIfNull(selected);
        return Flip(selected, value);
    }

    /// <summary>"Check all" of a choice list: adds the visible selectable values, except those set apart.</summary>
    public static IReadOnlySet<TValue> CheckAllChoice<TValue>(IReadOnlySet<TValue> selected, IReadOnlyList<SelectOption<TValue>> visible)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(visible);
        var next = new HashSet<TValue>(selected);
        next.UnionWith(visible.Where(o => !o.Disabled && !o.Apart).Select(o => o.Value));
        return next;
    }

    /// <summary>"Uncheck all" of a choice list: everything, or only the values found during a search.</summary>
    public static IReadOnlySet<TValue> UncheckAllChoice<TValue>(IReadOnlySet<TValue> selected, IReadOnlyList<SelectOption<TValue>> visible, bool searching)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(visible);
        if (!searching)
            return new HashSet<TValue>();

        var next = new HashSet<TValue>(selected);
        next.ExceptWith(visible.Select(o => o.Value));
        return next;
    }

    // ------------------------------------------------------------------ Filtering of a page's items

    /// <summary>An item passes the filter if no filter is set or if its value is selected.</summary>
    public static bool Matches<TValue>(IReadOnlySet<TValue> selected, TValue value)
    {
        ArgumentNullException.ThrowIfNull(selected);
        return selected.Count == 0 || selected.Contains(value);
    }

    /// <summary>An item with several values (tags) passes the filter if one of them is selected.</summary>
    public static bool MatchesAny<TValue>(IReadOnlySet<TValue> selected, IEnumerable<TValue> values)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(values);
        return selected.Count == 0 || values.Any(selected.Contains);
    }

    /// <summary>Values of a filter written "a,b,c" (page address): without blanks or duplicates.</summary>
    public static IReadOnlySet<string> ParseList(string? text) => new HashSet<string>(TextRules.CommaList(text), StringComparer.Ordinal);

    // ------------------------------------------------------------------ Clavier

    /// <summary>
    ///     Active row after a key press: arrows from one selectable row to the next (stopping at the ends), Home and End to the extremities; a
    ///     missing or greyed out active row starts again from the first selectable one. -1 if no row is.
    /// </summary>
    public static int Move(int active, IReadOnlyList<bool> enabled, string key)
    {
        ArgumentNullException.ThrowIfNull(enabled);
        var rows = Enumerable.Range(0, enabled.Count).Where(i => enabled[i]).ToList();
        if (rows.Count == 0)
            return -1;

        var current = rows.Contains(active) ? active : -1;
        return key switch
        {
            "Home" => rows[0],
            "End" => rows[^1],
            _ when current < 0 => rows[0],
            "ArrowDown" => rows.FirstOrDefault(i => i > current, current),
            "ArrowUp" => rows.LastOrDefault(i => i < current, current),
            _ => current
        };
    }

    // ------------------------------------------------------------------ Outils

    private static IEnumerable<TValue> Choosable<TValue>(IReadOnlyList<SelectOption<TValue>> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Where(o => !o.Disabled).Select(o => o.Value);
    }

    private static HashSet<TValue> Flip<TValue>(IReadOnlySet<TValue> selected, TValue value)
    {
        var next = new HashSet<TValue>(selected);
        if (!next.Remove(value))
            next.Add(value);
        return next;
    }

    // All the selectable values ticked = no filter (unless asked otherwise).
    private static IReadOnlySet<TValue> Collapse<TValue>(HashSet<TValue> next, IReadOnlyList<SelectOption<TValue>> options, bool keepAll)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (keepAll)
            return next;
        var choosable = Choosable(options).ToList();
        return choosable.Count > 0 && choosable.All(next.Contains) ? new HashSet<TValue>() : next;
    }
}
