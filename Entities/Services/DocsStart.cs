using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>A "Where to start" step of the home of a help: number, short label, targeted page (and its anchor), full text.</summary>
/// <param name="Number">Rank of the step (1, 2…), in page order.</param>
/// <param name="Label">First bold text of the item, otherwise the text of its link, capitalized.</param>
/// <param name="Slug">Targeted page: the first "page.md" link of the item.</param>
/// <param name="Anchor">Link anchor ("mon-labo"), or null.</param>
/// <param name="Hint">Full text of the item, without Markdown (tile hover).</param>
public sealed record DocsStep(int Number, string Label, string Slug, string? Anchor, string Hint);

/// <summary>
///     Pure core of the "Where to start" tiles of the help table of contents: the numbered list ("1.", "2."…) of the
///     "## Par où commencer" section of the home page of a help (docs/espace-*.md). Each item that cites a help page becomes a
///     step; a bulleted list of the same section ("Next") remains page text.
/// </summary>
public static partial class DocsStart
{
    /// <summary>Title of the section read.</summary>
    public const string Heading = "Par où commencer";

    /// <summary>The same section in the English help (docs/en).</summary>
    public const string HeadingEnglish = "Getting started";

    /// <summary>Steps of the page, in order; empty if the page has no numbered "Par où commencer" section.</summary>
    public static IReadOnlyList<DocsStep> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return [];

        var items = new List<StringBuilder>();
        var inSection = false;
        var fenced = false;
        StringBuilder? current = null;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (FenceRegex().IsMatch(line))
            {
                fenced = !fenced;
                current = null;
                continue;
            }

            if (fenced)
                continue;

            var heading = HeadingRegex().Match(line);
            if (heading.Success)
            {
                var level = heading.Groups["level"].Length;
                if (level <= 2)
                    inSection = level == 2 && (Same(heading.Groups["text"].Value, Heading) || Same(heading.Groups["text"].Value, HeadingEnglish));
                current = null;
                continue;
            }

            if (!inSection)
                continue;

            var ordered = OrderedItemRegex().Match(line);
            if (ordered.Success)
            {
                current = new StringBuilder(line[ordered.Length..].Trim());
                items.Add(current);
            }
            else if (current is not null && line.Length > 0 && char.IsWhiteSpace(line[0]) && line.Trim().Length > 0)
                current.Append(' ').Append(line.Trim());
            else
                current = null;
        }

        var steps = new List<DocsStep>();
        foreach (var item in items.Select(i => i.ToString()))
        {
            var link = LinkRegex().Matches(item).FirstOrDefault(m => DocsLinks.IsSlug(DocsLinks.PageOf(m.Groups["url"].Value)));
            if (link is null)
                continue;

            var url = link.Groups["url"].Value;
            var hash = url.IndexOf('#', StringComparison.Ordinal);
            var bold = BoldRegex().Match(item);
            var label = DocsSections.Plain(bold.Success ? bold.Groups["text"].Value : link.Groups["text"].Value);
            if (label.Length > 0)
                label = char.ToUpper(label[0], CultureInfo.CurrentCulture) + label[1..];
            steps.Add(new DocsStep(steps.Count + 1, label, DocsLinks.PageOf(url)!, hash < 0 ? null : url[(hash + 1)..], DocsSections.Plain(item)));
        }

        return steps;
    }

    /// <summary>Same title, ignoring case and accents.</summary>
    private static bool Same(string a, string b) => string.Equals(DocsSections.Fold(a.Trim()), DocsSections.Fold(b), StringComparison.Ordinal);

    [GeneratedRegex(@"^\s*(```|~~~)", RegexOptions.CultureInvariant)]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"^(?<level>#{1,6})\s+(?<text>.+?)\s*#*\s*(\{#[^}]*\}\s*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\d+[.)]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedItemRegex();

    [GeneratedRegex(@"(?<!!)\[(?<text>[^\]]*)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\*\*(?<text>[^*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex BoldRegex();
}
