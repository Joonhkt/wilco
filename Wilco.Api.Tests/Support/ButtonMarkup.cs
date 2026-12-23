using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Button of the markup: line (1 = first), CSS classes, icons shown before its text (name <c>bi-…</c>, or the class as is
///     if it is computed), fixed label (the start of the text, up to the first Razor expression, without a trailing "…"; empty if it is
///     computed), link that leads elsewhere (arrow or chevron after the text) and excerpt.
/// </summary>
internal sealed record MarkupButton(int Line, IReadOnlyList<string> Classes, IReadOnlyList<string> IconsBeforeText, string Label, bool Navigates,
    bool HasText, string Snippet)
{
    /// <summary>Command button (<c>btn-cmd</c> class): it carries the icon of its command (<c>CommandIcons</c>), the same on every page.</summary>
    public bool IsCommand => Classes.Contains("btn-cmd");
}

/// <summary>
///     Key figure tile of the markup: line, class that designates it, icon drawn inside (directly or through a fragment of the file),
///     clickable (link, button, @onclick, or background link <c>…-cover</c> placed inside), excerpt.
/// </summary>
internal sealed record MarkupTile(int Line, string Class, bool HasIcon, bool Clickable, string Snippet);

/// <summary>Styled button (<c>btn</c> class) made of an icon alone: line, classes, accessible name (title or aria-label), excerpt.</summary>
internal sealed record IconButton(int Line, IReadOnlyList<string> Classes, bool Named, string Snippet);

/// <summary>
///     Reading of the Razor markup for the button rule (a small icon before the text of each button, the same for a
///     command on every page; an arrow after the text of a link that leads elsewhere; an icon alone with title and aria-label)
///     and for key figure tiles (an icon in each). Read are the <c>&lt;button&gt;</c> elements, and the <c>&lt;a&gt;</c>,
///     <c>&lt;NavLink&gt;</c> and <c>&lt;label&gt;</c> (file choice) styled as a button or a tab (<c>btn</c>, <c>btn-…</c>, <c>…-btn</c>,
///     <c>dc-tab</c> class), as well as the main button of an armed dialog (<c>&lt;ArmedSubmit&gt;</c>: <c>btn</c> class and its CssClass; the
///     component itself, whose content comes from the dialog, is not read). An icon is
///     "before a text" when what follows it in the button is a text, a Razor expression or a text tag; the following do not count:
///     whitespace, a Razor comment, the header of an <c>@if</c>, the loading spinner, a screen-reader-only text, a
///     closing tag, or the end of a block followed by an <c>else</c> (icon and text are then two branches, never shown together).
/// </summary>
internal static partial class ButtonMarkup
{
    /// <summary>All buttons of the markup (button tag, or link styled as a button or a tab).</summary>
    public static IReadOnlyList<MarkupButton> Buttons(string markup)
    {
        var buttons = new List<MarkupButton>();
        foreach (Match element in ElementRegex().Matches(markup))
        {
            var armed = element.Groups["tag"].Value == "ArmedSubmit";
            var classes = armed ? ["btn", .. Classes(element.Groups["attrs"].Value.Replace("CssClass=", "class=", StringComparison.Ordinal))] : Classes(element.Groups["attrs"].Value);
            if (element.Groups["tag"].Value != "button" && !armed && !classes.Any(IsButtonClass))
                continue;

            var inner = element.Groups["inner"].Value;
            if (inner.Trim() == "@ChildContent")
                continue;
            var icons = IconRegex().Matches(inner).Where(icon => TextFollows(inner, icon.Index + icon.Length)).Select(icon => IconName(icon.Value)).ToList();
            buttons.Add(new MarkupButton(markup.AsSpan(0, element.Index).Count('\n') + 1, classes, icons, StaticLabel(inner),
                TrailingArrowRegex().IsMatch(inner), HasText(inner), WhitespaceRegex().Replace(element.Value, " ")));
        }

        return buttons;
    }

    /// <summary>Buttons whose label follows an icon.</summary>
    public static IReadOnlyList<MarkupButton> IconsBeforeText(string markup) => Buttons(markup).Where(b => b.IconsBeforeText.Count > 0).ToList();

    /// <summary>
    ///     Buttons and links of class <c>btn</c> with no other content than an icon (and possibly a screen reader text): the rule wants
    ///     the <c>btn-icon</c> class (square shape) and a name, <c>title</c> or <c>aria-label</c>.
    /// </summary>
    public static IReadOnlyList<IconButton> IconOnlyButtons(string markup)
    {
        var buttons = new List<IconButton>();
        foreach (Match element in ElementRegex().Matches(markup))
        {
            var attrs = element.Groups["attrs"].Value;
            var classes = Classes(attrs);
            var inner = element.Groups["inner"].Value;
            if (!classes.Contains("btn") || !IconRegex().IsMatch(inner) || HasText(inner))
                continue;

            buttons.Add(new IconButton(markup.AsSpan(0, element.Index).Count('\n') + 1, classes, NameRegex().IsMatch(attrs),
                WhitespaceRegex().Replace(element.Value, " ")));
        }

        return buttons;
    }

    /// <summary>
    ///     Key figure tiles: each element with a class retained by <paramref name="isTile" />, with its content up to the
    ///     matching closing tag. The icon counts whether it is written in the tile or in a fragment of the file that it calls
    ///     (<c>@Body(tone, icon, …)</c> defined by <c>RenderFragment Body(…) =&gt; __builder =&gt;</c>).
    /// </summary>
    public static IReadOnlyList<MarkupTile> Tiles(string markup, Func<string, bool> isTile)
    {
        var fragments = FragmentRegex().Matches(markup).GroupBy(m => m.Groups["name"].Value).ToDictionary(g => g.Key, g => g.First().Groups["body"].Value);
        var tiles = new List<MarkupTile>();
        foreach (Match open in OpenTagRegex().Matches(markup))
        {
            if (open.Groups["self"].Value.Length > 0)
                continue;
            var tile = Classes(open.Groups["attrs"].Value).FirstOrDefault(isTile);
            if (tile is null)
                continue;

            var inner = Inner(markup, open);
            var clickable = open.Groups["tag"].Value is "a" or "button" or "NavLink" || open.Groups["attrs"].Value.Contains("@onclick", StringComparison.Ordinal)
                            || CoverLinkRegex().IsMatch(inner);
            tiles.Add(new MarkupTile(markup.AsSpan(0, open.Index).Count('\n') + 1, tile, DrawsIcon(inner, fragments, 0), clickable,
                WhitespaceRegex().Replace(open.Value, " ")));
        }

        return tiles;
    }

    /// <summary>Content of an element up to the matching closing tag of the same name (nested elements of the same name are counted).</summary>
    private static string Inner(string markup, Match open)
    {
        var tag = Regex.Escape(open.Groups["tag"].Value);
        var depth = 1;
        foreach (Match next in Regex.Matches(markup[open.Index..], $"""<(?<close>/?){tag}\b(?:[^>"]|"[^"]*")*?(?<self>/?)>""").Skip(1))
        {
            if (next.Groups["close"].Value.Length > 0)
                depth--;
            else if (next.Groups["self"].Value.Length == 0)
                depth++;
            if (depth == 0)
                return markup.Substring(open.Index + open.Length, next.Index - open.Length);
        }

        return markup[(open.Index + open.Length)..];
    }

    /// <summary>
    ///     Is a Bootstrap Icons icon, or a drawing in its place (ring, curve: an <c>svg</c>), drawn: written there, or in a
    ///     called fragment (three levels at most)?
    /// </summary>
    private static bool DrawsIcon(string inner, IReadOnlyDictionary<string, string> fragments, int depth) =>
        IconRegex().IsMatch(inner) || inner.Contains("<svg", StringComparison.Ordinal) || (depth < 3 && FragmentCallRegex().Matches(inner)
            .Any(call => fragments.TryGetValue(call.Groups["name"].Value, out var body) && DrawsIcon(body, fragments, depth + 1)));

    private static string[] Classes(string attrs)
    {
        var classMatch = ClassRegex().Match(attrs);
        return classMatch.Success ? classMatch.Groups["classes"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    /// <summary>Name of an icon: its <c>bi-…</c> class, or its whole class when it is computed (<c>bi @action.Icon</c>).</summary>
    private static string IconName(string icon)
    {
        var classes = ClassRegex().Match(icon).Groups["classes"].Value;
        return classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(c => c.StartsWith("bi-", StringComparison.Ordinal)) ?? classes;
    }

    /// <summary>
    ///     Fixed label of the button: its text without icons, spinner, hidden text or Razor structure, cut at the first expression
    ///     ("Migrer @SelectedGuests.Count VM": "Migrer"), without a trailing "…" ("Détruire…": "Détruire"); a translated text
    ///     ("@T("Revenir")") counts as its French text, cut at its first value ("@T("Migrer {0} VM", n)": "Migrer").
    /// </summary>
    private static string StaticLabel(string inner)
    {
        var text = TranslatedRegex().Replace(inner, m => PlaceholderRegex().Replace(m.Groups["text"].Value.Replace("\\\"", "\"", StringComparison.Ordinal), "@"));
        text = IconRegex().Replace(text, " ");
        text = NonTextRegex().Replace(text, " ");
        text = TagRegex().Replace(text, " ");
        var expression = text.IndexOf('@', StringComparison.Ordinal);
        if (expression >= 0)
            text = text[..expression];
        return WhitespaceRegex().Replace(text, " ").Trim().TrimEnd('…').TrimEnd();
    }

    /// <summary>Does the content show a text (apart from icons, spinner, hidden text, comments and Razor structure)?</summary>
    private static bool HasText(string inner)
    {
        var rest = IconRegex().Replace(inner, " ");
        rest = NonTextRegex().Replace(rest, " ");
        return TagRegex().Replace(rest, " ").Trim().Length > 0;
    }

    private static bool IsButtonClass(string token) =>
        token == "btn" || token.StartsWith("btn-", StringComparison.Ordinal) || token.EndsWith("-btn", StringComparison.Ordinal) || token == "dc-tab";

    /// <summary>Is what follows the icon (from <paramref name="position" /> on) a text shown with it?</summary>
    private static bool TextFollows(string inner, int position)
    {
        while (true)
        {
            while (position < inner.Length && char.IsWhiteSpace(inner[position]))
                position++;
            if (position >= inner.Length)
                return false;

            if (inner[position] == '}')
            {
                // End of a block: followed by an "else", the icon and what follows are two branches; otherwise, what follows is shown with the icon.
                position++;
                while (position < inner.Length && char.IsWhiteSpace(inner[position]))
                    position++;
                if (inner.AsSpan(position).StartsWith("else", StringComparison.Ordinal))
                    return false;
                continue;
            }

            if (IconRegex().Match(inner, position) is { Success: true } next && next.Index == position)
                return false; // the next icon is examined on its own

            var skipped = SkipRegex().Match(inner, position);
            if (skipped.Success && skipped.Index == position)
            {
                position += skipped.Length;
                continue;
            }

            return true;
        }
    }

    [GeneratedRegex("""<(?<tag>button|a|NavLink|label|ArmedSubmit)\b(?<attrs>(?:[^>"]|"[^"]*")*)>(?<inner>.*?)</\k<tag>>""", RegexOptions.Singleline)]
    private static partial Regex ElementRegex();

    [GeneratedRegex("""<(?<tag>[A-Za-z][\w.]*)\b(?<attrs>(?:[^>"]|"[^"]*")*?)(?<self>/?)>""")]
    private static partial Regex OpenTagRegex();

    /// <summary>Render fragment of a file: <c>RenderFragment Nom(…) =&gt; __builder =&gt; { … };</c>.</summary>
    [GeneratedRegex("""RenderFragment(?:<[^>]+>)?\s+(?<name>\w+)\s*(?:\([^)]*\))?\s*=>\s*(?:\w+\s*=>\s*)?(?<body>.*?)\n\s*\};""", RegexOptions.Singleline)]
    private static partial Regex FragmentRegex();

    [GeneratedRegex("""@(?<name>\w+)\(""")]
    private static partial Regex FragmentCallRegex();

    /// <summary>Background link of a tile (<c>&lt;a class="rp-tile-cover" href…&gt;</c>): the whole tile leads to its page.</summary>
    [GeneratedRegex("""<a\b[^>]*\bclass="[^"]*-cover\b""")]
    private static partial Regex CoverLinkRegex();

    [GeneratedRegex("""\bclass="(?<classes>[^"]*)""")]
    private static partial Regex ClassRegex();

    [GeneratedRegex("""<i\b(?:[^>"]|"[^"]*")*?\bclass="(?:[^"]*\s)?bi(?:\s[^"]*)?"(?:[^>"]|"[^"]*")*>\s*</i>""")]
    private static partial Regex IconRegex();

    /// <summary>Arrow or chevron after the text (last element of the button): a link that leads elsewhere, a file, a menu.</summary>
    [GeneratedRegex("""<i\b[^>]*\bclass="bi (?:bi-arrow-right|bi-arrow-up-right|bi-download|bi-chevron-down)\b[^"]*"[^>]*>\s*</i>\s*$""")]
    private static partial Regex TrailingArrowRegex();

    /// <summary>What does not show as a text: Razor comment, @if header, spinner, hidden text, closing tag.</summary>
    [GeneratedRegex("""\G(?:@\*.*?\*@|@if\s*\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)\s*\{|<LoadingSpinner\b[^>]*/>|<span\b[^>]*\bvisually-hidden\b[^>]*>.*?</span>|</\w+>)""", RegexOptions.Singleline)]
    private static partial Regex SkipRegex();

    /// <summary>What shows no text: hidden text, spinner, Razor comment, structure of an @if.</summary>
    [GeneratedRegex("""<span\b[^>]*\bvisually-hidden\b[^>]*>.*?</span>|<LoadingSpinner\b[^>]*/>|@\*.*?\*@|@if\s*\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)|\belse\b|[{}]""", RegexOptions.Singleline)]
    private static partial Regex NonTextRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex("""(?:^|\s)(?:title|aria-label)=""")]
    private static partial Regex NameRegex();

    /// <summary>Translated text: @T("Migrer {0} VM", n) reads "Migrer @ VM", the French text being the key.</summary>
    [GeneratedRegex("""@(?:Text\.)?T\("(?<text>(?:[^"\\]|\\.)*)"(?:\s*,(?:[^()]|\([^()]*\))*)?\)""")]
    private static partial Regex TranslatedRegex();

    [GeneratedRegex(@"\{\d+[^}]*\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
