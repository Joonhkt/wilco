namespace Entities.Services;

/// <summary>
///     Objects targeted by a same action (VM, snapshot, node, disk, storage, account…): one object per line, everywhere (rule of the
///     test "List of objects for a same action"). The sentence ends with ":", the list follows, one line per object; the screen
///     renders the line breaks (<c>ObjectLines</c> component, or <c>white-space: pre-line</c> for a toast or a notification).
/// </summary>
public static class ObjectList
{
    /// <summary>Object separator: a line break.</summary>
    public const string Separator = "\n";

    /// <summary>The objects, one per line, in their order.</summary>
    public static string Lines(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return string.Join(Separator, items);
    }

    /// <summary>
    ///     The objects following a sentence ending with ":" (resx text "… :{n}", without a space before {n}): a single object stays on
    ///     the line (": vm1"), several go below, one per line; nothing for an empty list.
    /// </summary>
    public static string Block(IEnumerable<string> items) => Block(Lines(items));

    /// <summary><see cref="Block(IEnumerable{string})" /> for lines already built (e.g. <c>InventoryBulkRules.Names</c>, "+N" included).</summary>
    public static string Block(string lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Length == 0 ? "" : lines.Contains('\n', StringComparison.Ordinal) ? Separator + lines : " " + lines;
    }

    /// <summary><see cref="Block(IEnumerable{string})" /> for numbers (VM, tasks): one per line, written without a language separator.</summary>
    public static string Block<T>(IEnumerable<T> items) where T : struct, IFormattable =>
        Block(items.Select(i => i.ToString(null, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>
    ///     Objects following a sentence written in plain text ("Text: {0}"): a single object stays on the line, several go below, one per
    ///     line; the screen renders the line breaks (<c>ObjectLines</c> component). Nothing for an empty list.
    /// </summary>
    public static string Below<T>(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var lines = items.Select(Text).ToList();
        return lines.Count > 1 ? Separator + string.Join(Separator, lines) : string.Join(Separator, lines);
    }

    /// <summary>
    ///     Like <see cref="Below{T}" /> for a long list: the first <paramref name="max" /> objects, one per line, then "and N others"
    ///     (the full detail stays in the tooltip or the page).
    /// </summary>
    public static string BelowCapped(IReadOnlyList<string> names, int max = 6)
    {
        ArgumentNullException.ThrowIfNull(names);
        var limit = Math.Max(1, max);
        return names.Count <= limit
            ? Below(names)
            : Below([.. names.Take(limit), $"{Entities.Resources.Messages.Words_And} {Words.N(names.Count - limit, Entities.Resources.Messages.Words_Other, Entities.Resources.Messages.Words_Others)}"]);
    }

    /// <summary>
    ///     Values that stay on one line, separated by commas: ports, rights, versions, options, days, tags, columns of a table or a CSV
    ///     export, label of a badge. Never objects targeted by a same action (<see cref="Below{T}" />).
    /// </summary>
    public static string Values<T>(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return string.Join(", ", items);
    }

    /// <summary>Objects of a tooltip or a <c>title</c> attribute: one per line (the browser renders the line break).</summary>
    public static string Lines<T>(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return string.Join(Separator, items.Select(Text));
    }

    private static string Text<T>(T item) => item is IFormattable f ? f.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : item?.ToString() ?? "";

    /// <summary>Lines of a text rendered by the screen (one per object); empty lines are dropped.</summary>
    public static IReadOnlyList<string> Split(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
