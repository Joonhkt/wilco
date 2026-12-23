using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Entities.Localization;
using Entities.Services;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Wilco.Services;

/// <summary>
///     Rendered help page: title (first "# "), HTML, slug, "## " and "### " headings with their anchor ("On this page", link to a
///     section) and text passages per section (full-text search).
/// </summary>
public sealed record DocPage(string Slug, string Title, string Html, IReadOnlyList<DocsHeading> Headings, IReadOnlyList<DocsPassage> Passages);

/// <summary>
///     Online help: the Markdown pages of docs/ (copied next to the application), rendered by Markdig. docs/README.md groups the
///     pages into one help per space, plus common pages (see <see cref="DocsSections" />). Raw HTML disabled: only the
///     Markdown is rendered. In English, each page is read from docs/en, and falls back to French as long as it is not translated
///     (<see cref="DocsLanguage" />).
/// </summary>
public sealed class DocsService(IWebHostEnvironment environment)
{
    private static readonly MarkdownPipeline _Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();

    // Rendered pages kept in memory, except in development (a page modified in docs/ shows up there on reload). Only existing pages
    // go in: an invented help address (/help/n-importe-quoi) does not make it grow, its size stays that of docs/.
    private readonly ConcurrentDictionary<string, DocPage> _Cache = new(StringComparer.Ordinal);
    private readonly bool _Cached = !environment.IsDevelopment();

    // Table of contents and "Where to start" steps, kept like the pages: read again on each navigation (help button), they
    // were read from disk every time. Key: the file read (its language) and the application name.
    private readonly ConcurrentDictionary<string, IReadOnlyList<DocsSection>> _Sections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<DocsStep>> _Steps = new(StringComparer.Ordinal);

    public string Root { get; } = ResolveRoot(environment);

    /// <summary>"slug" page ("README": the repository index), or null if it does not exist; "{app}" becomes the application name there.</summary>
    public DocPage? Get(string slug)
    {
        var page = Cached(slug);
        return page is null ? null : page with { Title = AppIdentity.Apply(page.Title), Html = AppIdentity.Apply(page.Html, WebUtility.HtmlEncode(AppIdentity.Name)) };
    }

    private DocPage? Cached(string slug)
    {
        var english = Text.IsEnglish;
        // The application name (white label) is part of the key: an already rendered page follows a changed name.
        var key = $"{DocsLanguage.CacheKey(slug, english)}|{AppIdentity.Name}";
        if (_Cached && _Cache.TryGetValue(key, out var cached))
            return cached;
        var page = Load(slug, english);
        if (_Cached && page is not null)
            _Cache.TryAdd(key, page);
        return page;
    }

    /// <summary>Table of contents of the help: the sections of docs/README.md (one per space, plus the common pages), kept except in development; "{app}" becomes the application name there.</summary>
    public IReadOnlyList<DocsSection> Sections()
    {
        if (PathOf("README.md") is not { } readme)
            return [];
        var key = $"{readme}|{AppIdentity.Name}";
        if (_Cached && _Sections.TryGetValue(key, out var kept))
            return kept;
        var sections = DocsSections.Parse(AppIdentity.Apply(File.ReadAllText(readme)));
        if (_Cached)
            _Sections[key] = sections;
        return sections;
    }

    /// <summary>"Where to start" steps of a page (the home of a help), kept except in development; empty if the page has none.</summary>
    public IReadOnlyList<DocsStep> Steps(string slug)
    {
        if ((DocsLinks.IsSlug(slug) ? PathOf($"{slug}.md") : null) is not { } path)
            return [];
        var key = $"{path}|{AppIdentity.Name}";
        if (_Cached && _Steps.TryGetValue(key, out var kept))
            return kept;
        var steps = DocsStart.Parse(AppIdentity.Apply(File.ReadAllText(path)));
        if (_Cached)
            _Steps[key] = steps;
        return steps;
    }

    /// <summary>Text passages of a page (one per section), for search; empty if the page does not exist.</summary>
    public IReadOnlyList<DocsPassage> Passages(string slug) => Cached(slug)?.Passages ?? [];

    public string? ImagePath(string file) => DocsLinks.IsImage(file) && File.Exists(Path.Combine(Root, "images", file)) ? Path.Combine(Root, "images", file) : null;

    /// <summary>File read in the person's language (docs/en in English, if it exists), otherwise in French; null if it does not exist.</summary>
    private string? PathOf(string file, bool? english = null) => DocsLanguage.PathOf(Root, file, english ?? Text.IsEnglish, File.Exists);

    private DocPage? Load(string slug, bool english)
    {
        var file = slug == "README" ? "README.md" : DocsLinks.IsSlug(slug) ? $"{slug}.md" : null;
        var path = file is null ? null : PathOf(file, english);
        if (path is null)
            return null;

        // {app} replaced before Markdig, which would read it as an attribute ("{key=value}") and make it disappear.
        var document = Markdown.Parse(AppIdentity.Apply(File.ReadAllText(path)), _Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
            link.Url = DocsLinks.Rewrite(link.Url, slug);
        // Raw HTML disabled, but not "<javascript:…>" links nor "{onclick=…}" attributes: removed too.
        foreach (var link in document.Descendants<AutolinkInline>().Where(l => !DocsLinks.IsSafeUrl(l.Url)))
            link.Url = "#";
        foreach (var node in document.Descendants())
            node.TryGetAttributes()?.Properties?.RemoveAll(p => !DocsLinks.IsSafeAttribute(p.Key));
        var title = document.Descendants<HeadingBlock>().FirstOrDefault(h => h.Level == 1)?.Inline?.FirstChild?.ToString() ?? slug;
        var headings = new List<DocsHeading>();
        var passages = new List<DocsPassage>();
        Index(document, title, headings, passages);
        using var writer = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(writer);
        _Pipeline.Setup(renderer);
        renderer.Render(document);
        return new DocPage(slug, title, writer.ToString(), headings, passages);
    }

    /// <summary>
    ///     "## " and "### " headings with their anchor, plain text of each section, and on each heading the button that copies its link
    ///     (<c>data-anchor</c>, read by <c>docsHelper</c> in dialog-helper.js). The anchors are those of Markdig: "{#ancre}" written
    ///     first, otherwise the automatic ASCII identifier, made unique.
    /// </summary>
    private static void Index(MarkdownDocument document, string title, List<DocsHeading> headings, List<DocsPassage> passages)
    {
        var label = Text.T("Copier le lien de cette section");
        var heading = title;
        string? anchor = null;
        var text = new StringBuilder();

        void Close()
        {
            if (text.Length > 0)
                passages.Add(new DocsPassage(heading, anchor, text.ToString().Trim()));
            text.Clear();
        }

        foreach (var block in document)
        {
            if (block is HeadingBlock { Level: >= 2 and <= 3 } h && h.GetAttributes().Id is { Length: > 0 } id)
            {
                Close();
                heading = PlainText(h.Inline);
                anchor = id;
                headings.Add(new DocsHeading(heading, id, h.Level));
                h.Inline ??= new ContainerInline();
                h.Inline.AppendChild(new HtmlInline(
                    $"<button type=\"button\" class=\"doc-anchor\" data-anchor=\"{WebUtility.HtmlEncode(id)}\" title=\"{WebUtility.HtmlEncode(label)}\" aria-label=\"{WebUtility.HtmlEncode(label)}\"><i class=\"bi bi-link-45deg\" aria-hidden=\"true\"></i></button>"));
            }
            else if (block is HeadingBlock { Level: 1 })
                continue;
            else
                Collect(block, text);
        }

        Close();
    }

    private static void Collect(Block block, StringBuilder text)
    {
        switch (block)
        {
            case LeafBlock leaf:
                if (leaf.Inline is not null)
                    text.Append(PlainText(leaf.Inline));
                else if (leaf is CodeBlock)
                    text.Append(leaf.Lines.ToString());
                text.Append(' ');
                break;
            case ContainerBlock container:
                foreach (var child in container)
                    Collect(child, text);
                break;
        }
    }

    private static string PlainText(ContainerInline? inline)
    {
        if (inline is null)
            return "";
        var text = new StringBuilder();
        foreach (var node in inline.Descendants())
        {
            switch (node)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case LineBreakInline:
                    text.Append(' ');
                    break;
            }
        }

        return text.ToString().Trim();
    }

    /// <summary>docs/ published with the application; in development, the one at the root of the repository (changes visible without rebuild).</summary>
    private static string ResolveRoot(IWebHostEnvironment environment)
    {
        var source = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "docs"));
        return environment.IsDevelopment() && Directory.Exists(source) ? source : Path.Combine(AppContext.BaseDirectory, "docs");
    }
}
