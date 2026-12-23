using System.Text;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;

namespace Entities.Services;

/// <summary>A page of the help table of contents, and the subtitle ("###") under which docs/README.md files it.</summary>
/// <param name="Slug">Page (docs/{slug}.md).</param>
/// <param name="Group">"###" subtitle that files it, or null.</param>
/// <param name="Label">Link text in the table of contents (help tile), or null.</param>
/// <param name="Description">What follows the "—" dash of the table of contents, as plain text (tile hover), or null.</param>
public sealed record DocsEntry(string Slug, string? Group, string? Label = null, string? Description = null);

/// <summary>
///     A "##" section of docs/README.md: the help of a space (<see cref="Space" />), opened by its first page, or the common
///     pages, added to the table of contents of each help.
/// </summary>
public sealed record DocsSection(string Title, IReadOnlyList<DocsEntry> Entries)
{
    /// <summary>Space whose help the section is, or null (common pages, unknown section).</summary>
    public string? Space => DocsSections.SpaceOf(Title);

    public bool IsCommon => string.Equals(Title.Trim(), DocsSections.Common, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(Title.Trim(), DocsSections.CommonEnglish, StringComparison.OrdinalIgnoreCase);

    /// <summary>Home page of the help: the first one of the section.</summary>
    public string? Home => Entries.Count > 0 ? Entries[0].Slug : null;
}

/// <summary>A "##" or "###" title of a help page, and its anchor (automatic ASCII identifier, or a written "{#anchor}").</summary>
public sealed record DocsHeading(string Text, string Anchor, int Level);

/// <summary>A passage of a page: the plain text under a title (or before the first one, null anchor), for the text search.</summary>
public sealed record DocsPassage(string Heading, string? Anchor, string Text);

/// <summary>What /aide[/{page}][?espace=…] shows: the displayed help, the page, or the refused space.</summary>
/// <param name="Space">Displayed help (tab, table of contents); null if the person has no space.</param>
/// <param name="Slug">Page to display; null if it is refused, or if the help has no page yet.</param>
/// <param name="Denied">Space of the requested page (or help), which the person does not have: polite refusal.</param>
/// <param name="Reserved">Reserved page (<see cref="DocsSections.ReservedFor" />) requested by its address without the rights it describes: refused.</param>
public sealed record HelpTarget(string? Space, string? Slug, string? Denied = null, bool Reserved = false)
{
    /// <summary>Page requested by its address (/help/xyz) that does not exist: neither refused nor reserved, but without text to show.</summary>
    public bool IsMissing(bool pageExists) => Denied is null && !Reserved && Slug is not null && !pageExists;
}

/// <summary>
///     The three helps: docs/README.md files the pages into "## Infrastructure", "## Labo", "## Clients" sections (one help per
///     space, whose first page is the home) and "## Commun" (pages useful to everyone, added to each help). Each section is
///     a list of links, in table of contents order; a "###" files the pages under a subtitle there. The file reads as is on GitLab.
/// </summary>
public static partial class DocsSections
{
    /// <summary>Title of the section of the pages common to all helps.</summary>
    public const string Common = "Commun";

    /// <summary>The same title in the English help (docs/en/README.md).</summary>
    public const string CommonEnglish = "Common";

    /// <summary>Address parameter that chooses the help: /help?espace=labo.</summary>
    public const string SpaceParameter = "espace";

    /// <summary>Steering page (management), filed in the infrastructure help.</summary>
    public const string PilotagePage = "pilotage";

    /// <summary>
    ///     Reserved help pages: the set of roles that describes their rights (administration of the Lab and of Clients, development,
    ///     operation numbers), null for a page open to everyone. The table of contents, the menu and the search hide them from others, and
    ///     <see cref="Resolve" /> refuses them to whoever types them by hand.
    /// </summary>
    public static string? ReservedFor(string slug) => slug switch
    {
        "labo-admin" => UserRoles.ManageLabo,
        "clients-admin" => $"{UserRoles.ManageClientsRegistry},{UserRoles.ManageClientsCatalog}",
        "developpement" => UserRoles.ManageSettings,
        "numeros" => UserRoles.ReadAudit,
        // "For everyone" only offers the pages the person can open: settings, configuration backup, measurements, status.
        "configuration" or "architecture" or "metriques" => UserRoles.ManageSettings,
        "etat-wilco" => UserRoles.ReadWilcoState,
        _ => null
    };

    /// <summary>
    ///     Pages open to management (Management profile) even without the Infrastructure space: steering and the dashboard, which are its whole
    ///     application.
    /// </summary>
    public static readonly IReadOnlyList<string> PilotagePages = [PilotagePage, "dashboard"];

    /// <summary>Spaces that have a help: the recognized section titles and values of the "espace" parameter.</summary>
    private static readonly string[] _Spaces = [Spaces.Infrastructure, Spaces.Labo, Spaces.Clients];

    /// <summary>Section titles of the English help that differ from the space name ("## Lab").</summary>
    private static readonly IReadOnlyDictionary<string, string> _EnglishTitles =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Lab"] = Spaces.Labo };

    /// <summary>
    ///     "##" sections and their pages: the first "page.md" link of each list item, in order. What precedes the
    ///     first section, follows a "#" title or is inside a code block is ignored; a page only belongs to its first
    ///     section.
    /// </summary>
    public static IReadOnlyList<DocsSection> Parse(string markdown)
    {
        var sections = new List<(string Title, List<DocsEntry> Entries)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inSection = false;
        var fenced = false;
        string? group = null;
        // Current list item (whose description may continue on the following indented lines), or null.
        StringBuilder? description = null;
        DocsEntry? current = null;

        void Flush()
        {
            if (current is not null && description is not null)
            {
                var entries = sections[^1].Entries;
                var text = Plain(description.ToString());
                entries[^1] = current with { Description = text.Length == 0 ? null : text };
            }

            current = null;
            description = null;
        }

        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (FenceRegex().IsMatch(line))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced)
                continue;

            var heading = HeadingRegex().Match(line);
            if (heading.Success)
            {
                Flush();
                var level = heading.Groups["level"].Length;
                var text = heading.Groups["text"].Value;
                if (level <= 2)
                {
                    inSection = level == 2;
                    group = null;
                    if (inSection)
                        sections.Add((text, []));
                }
                else if (level == 3 && inSection)
                    group = text;

                continue;
            }

            if (!inSection)
                continue;
            if (!ListItemRegex().IsMatch(line))
            {
                // Indented continuation of the current item; an empty line or a paragraph ends it.
                if (description is not null && line.Length > 0 && char.IsWhiteSpace(line[0]) && line.Trim().Length > 0)
                    description.Append(' ').Append(line.Trim());
                else
                    Flush();
                continue;
            }

            Flush();
            var link = LinkRegex().Matches(line).FirstOrDefault(m => DocsLinks.IsSlug(DocsLinks.PageOf(m.Groups["url"].Value)));
            var slug = link is null ? null : DocsLinks.PageOf(link.Groups["url"].Value)!;
            if (link is null || slug is null || !seen.Add(slug))
                continue;

            current = new DocsEntry(slug, group, Plain(link.Groups["text"].Value));
            sections[^1].Entries.Add(current);
            var dash = line.IndexOf(" — ", link.Index + link.Length, StringComparison.Ordinal);
            description = new StringBuilder(dash < 0 ? "" : line[(dash + 3)..]);
        }

        Flush();
        return sections.Select(s => new DocsSection(s.Title, s.Entries)).ToList();
    }

    /// <summary>
    ///     Search of the help table of contents: each typed word appears in one of the texts (label, title, description), at the start of a word
    ///     ("sant" finds "santé", "mandat" does not find "recommandation"), ignoring case and accents; an
    ///     empty input keeps everything.
    /// </summary>
    public static bool Matches(string? query, params IEnumerable<string?> fields)
    {
        var words = Fold(TextRules.Search(query)).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
            return true;
        var haystack = Fold(string.Join(' ', fields.Where(f => !string.IsNullOrEmpty(f))));
        return words.All(w => StartsAWord(haystack, w));
    }

    private static bool StartsAWord(string haystack, string word)
    {
        for (var i = haystack.IndexOf(word, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            if (i == 0 || !char.IsLetterOrDigit(haystack[i - 1]))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Rank of a page in the results of the help table of contents (accents and case ignored): 0 the label or title starts with the first
    ///     typed word, 1 the label or title contains all the words, 2 the words are only in the description. "santé" puts the
    ///     Health page before the pages whose description mentions health.
    /// </summary>
    public static int Rank(string? query, string? label, string? title)
    {
        var words = Fold(TextRules.Search(query)).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
            return 0;
        var names = new[] { Fold(label), Fold(title) };
        if (names.Any(n => n.StartsWith(words[0], StringComparison.Ordinal)))
            return 0;
        return Matches(query, label, title) ? 1 : 2;
    }

    /// <summary>
    ///     Rank of a section in the help text search: 0 its title starts with the first typed word, 1 its title contains all the words,
    ///     2 the words are only in the body. "snapshot" puts the "Snapshots" section before a page that only mentions it in passing.
    /// </summary>
    public static int PassageRank(string? query, string? heading)
    {
        var words = Fold(TextRules.Search(query)).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
            return 0;
        if (Fold(heading).StartsWith(words[0], StringComparison.Ordinal))
            return 0;
        return Matches(query, heading) ? 1 : 2;
    }

    /// <summary>Length of a result excerpt, in characters.</summary>
    public const int ExcerptLength = 140;

    /// <summary>
    ///     "##" titles of a long page (at least <paramref name="minSections" /> sections, setting "interface.aide.sommaire-sections")
    ///     for "On this page"; empty otherwise.
    /// </summary>
    public static IReadOnlyList<DocsHeading> Outline(IReadOnlyList<DocsHeading> headings, int minSections) =>
        headings.Count(h => h.Level == 2) >= Math.Max(1, minSections) ? headings.Where(h => h.Level == 2).ToList() : [];

    /// <summary>
    ///     Excerpt of a text around the first searched word found (ignoring case and accents), cut at spaces; the
    ///     start of the text if no word is in it.
    /// </summary>
    public static string Excerpt(string? text, string? query, int length = ExcerptLength)
    {
        var plain = TextRules.Spaces().Replace(text ?? "", " ").Trim();
        if (plain.Length <= length)
            return plain;
        var start = 0;
        var folded = Fold(plain);
        if (folded.Length == plain.Length)
        {
            var hit = Fold(TextRules.Search(query)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => folded.IndexOf(w, StringComparison.Ordinal))
                .Where(i => i >= 0).DefaultIfEmpty(0).Min();
            start = Math.Max(0, hit - length / 4);
            if (start > 0 && plain.LastIndexOf(' ', start) is var space and >= 0)
                start = space + 1;
        }

        var end = Math.Min(plain.Length, start + length);
        if (end < plain.Length && plain.LastIndexOf(' ', end - 1, end - start) is var cut and > 0)
            end = cut;
        return plain[start..end].Trim();
    }

    /// <summary>Lowercase without accents: case- and accent-insensitive comparison and search.</summary>
    internal static string Fold(string? text) => TextFold.Fold(text);

    /// <summary>
    ///     Plain text of a one-line Markdown fragment: links keep their text, images disappear, bold, italic and code
    ///     lose their marks, spaces are collapsed.
    /// </summary>
    public static string Plain(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "";
        var text = ImageRegex().Replace(markdown, "");
        text = InlineLinkRegex().Replace(text, m => m.Groups["text"].Value);
        text = EmphasisRegex().Replace(text, "");
        return TextRules.Spaces().Replace(text, " ").Trim();
    }

    /// <summary>Named space (section title, "espace" parameter, case-insensitive), or null.</summary>
    public static string? SpaceOf(string? name) =>
        name is null ? null
        : Array.Find(_Spaces, s => string.Equals(s, name.Trim(), StringComparison.OrdinalIgnoreCase))
          ?? _EnglishTitles.GetValueOrDefault(name.Trim());

    /// <summary>Section that files this page, or null (page outside the table of contents).</summary>
    public static DocsSection? SectionOf(IReadOnlyList<DocsSection> sections, string slug) =>
        sections.FirstOrDefault(s => s.Entries.Any(e => e.Slug == slug));

    /// <summary>Help of this space, or null if docs/README.md has none.</summary>
    public static DocsSection? HelpOf(IReadOnlyList<DocsSection> sections, string? space) =>
        space is null ? null : sections.FirstOrDefault(s => s.Space == space);

    /// <summary>Common pages, or null.</summary>
    public static DocsSection? CommonOf(IReadOnlyList<DocsSection> sections) => sections.FirstOrDefault(s => s.IsCommon);

    /// <summary>Address of the help of a space (its home): "/help?espace=labo".</summary>
    public static string HelpUrl(string space) => $"{DocsLinks.BasePath}?{SpaceParameter}={space.ToLowerInvariant()}";

    /// <summary>Address of a page: "/help/navigation", or "/help/navigation?espace=labo" so that a common page stays in that help.</summary>
    public static string PageUrl(string slug, string? space = null) =>
        $"{DocsLinks.BasePath}/{slug}" + (space is null ? "" : $"?{SpaceParameter}={space.ToLowerInvariant()}");

    /// <summary>
    ///     Help and page to display. A page filed in the help of a space is displayed in that help, or refused if the person does not
    ///     have the space; a common page (or outside the table of contents) and the home are displayed in the requested help (<paramref name="requested" />,
    ///     the "espace" parameter), otherwise in that of the current space (<paramref name="current" />), otherwise in that of the home
    ///     space (infrastructure if allowed, otherwise the first space).
    /// </summary>
    /// <param name="sections">Sections of docs/README.md.</param>
    /// <param name="allowed">Spaces of the person.</param>
    /// <param name="slug">Requested page (/help/{slug}), null or "README" for the home.</param>
    /// <param name="requested">"espace" parameter of the address.</param>
    /// <param name="current">Space where the person is (last visited page).</param>
    /// <param name="extraPages">
    ///     Pages of a space help open to the person without that space (<see cref="PilotagePages" /> for management): they
    ///     are displayed in the open help, and the first one serves as home for whoever has no space.
    /// </param>
    /// <param name="inAny">
    ///     The person has one of the roles of a set (<see cref="UiAccess.InAny(string)" />): a reserved page without these roles is refused; null, no
    ///     check of reserved pages.
    /// </param>
    public static HelpTarget Resolve(IReadOnlyList<DocsSection> sections, IReadOnlyList<string> allowed, string? slug, string? requested,
        string? current, IReadOnlyList<string>? extraPages = null, Func<string, bool>? inAny = null)
    {
        var target = ResolveSpace(sections, allowed, slug, requested, current, extraPages);
        // Reserved page typed by hand (/help/numeros): refused, no longer only hidden from the table of contents, the menu and the search.
        return target.Slug is { } shown && inAny is not null && ReservedFor(shown) is { } roles && !inAny(roles)
            ? target with { Slug = null, Reserved = true }
            : target;
    }

    private static HelpTarget ResolveSpace(IReadOnlyList<DocsSection> sections, IReadOnlyList<string> allowed, string? slug, string? requested,
        string? current, IReadOnlyList<string>? extraPages)
    {
        string? Permitted(string? candidate) => candidate is not null && allowed.Contains(candidate) ? candidate : null;

        var extra = extraPages ?? [];
        var asked = SpaceOf(requested);
        var space = Permitted(asked) ?? Permitted(current) ?? Permitted(Spaces.Infrastructure) ?? (allowed.Count > 0 ? allowed[0] : null);

        if (string.IsNullOrEmpty(slug) || slug.Equals("README", StringComparison.OrdinalIgnoreCase))
        {
            if (asked is not null && Permitted(asked) is null)
                return new HelpTarget(space, null, asked);
            return space is null && extra.Count > 0 ? new HelpTarget(null, extra[0]) : new HelpTarget(space, HelpOf(sections, space)?.Home);
        }

        var owner = SectionOf(sections, slug)?.Space;
        if (owner is null)
            return new HelpTarget(space, slug);
        // Steering or dashboard opened from another help ("?espace=clients" link): they stay in that help, even for whoever
        // also has the Infrastructure space.
        if (Permitted(asked) is { } kept && extra.Contains(slug, StringComparer.Ordinal))
            return new HelpTarget(kept, slug);
        if (Permitted(owner) is not null)
            return new HelpTarget(owner, slug);
        return extra.Contains(slug, StringComparer.Ordinal) ? new HelpTarget(space, slug) : new HelpTarget(space, null, owner);
    }

    [GeneratedRegex(@"^\s*(```|~~~)", RegexOptions.CultureInvariant)]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"^(?<level>#{1,6})\s+(?<text>.+?)\s*#*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\s*(?:[-*+]|\d+[.)])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"(?<!!)\[(?<text>[^\]]*)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"\[(?<text>[^\]]*)\]\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineLinkRegex();

    [GeneratedRegex(@"\*\*|__|`|(?<![\w*])\*(?!\s)|(?<=\S)\*(?![\w*])", RegexOptions.CultureInvariant)]
    private static partial Regex EmphasisRegex();
}
