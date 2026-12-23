using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Documentation links (docs/*.md): written to be read as is on GitLab ("sante.md", "images/x.png"),
///     rewritten for the Help page of the application ("/help/sante", "/help/images/x.png").
/// </summary>
public static partial class DocsLinks
{
    public const string BasePath = "/help";

    /// <summary>
    ///     Rewritten link, or unchanged if it points elsewhere (http, other file type). A page anchor ("#seuils") becomes the address
    ///     of <paramref name="page" /> followed by the anchor: alone, it would be read from the site base ("/#seuils", the dashboard).
    /// </summary>
    public static string Rewrite(string? url, string? page = null)
    {
        // "javascript:", "data:"…: a doc link never runs a script in the Help page (rendered as raw HTML).
        if (!IsSafeUrl(url))
            return "#";
        if (!string.IsNullOrEmpty(url) && url.StartsWith('#') && page is not null && (page == "README" || IsSlug(page)))
            return (page == "README" ? BasePath : $"{BasePath}/{page}") + url;
        if (string.IsNullOrEmpty(url) || url.StartsWith('#') || url.Contains("://", StringComparison.Ordinal) || url.StartsWith("mailto:", StringComparison.Ordinal))
            return url ?? "";

        var clean = Relative(url);
        if (clean.StartsWith("images/", StringComparison.Ordinal))
            return $"{BasePath}/{clean}";

        var match = PageLinkRegex().Match(clean);
        if (!match.Success)
            return url;
        var slug = match.Groups["slug"].Value;
        var anchor = match.Groups["anchor"].Value;
        return (slug.Equals("README", StringComparison.OrdinalIgnoreCase) ? BasePath : $"{BasePath}/{slug}") + anchor;
    }

    /// <summary>
    ///     Address without scheme (relative, anchor) or in http, https or mailto. Browsers ignore spaces and control characters
    ///     in a scheme ("java&#9;script:"): they are removed before reading it.
    /// </summary>
    public static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return true;
        var compact = new string([.. url.Where(c => c > ' ' && c != '\u007f')]);
        var colon = compact.IndexOf(':', StringComparison.Ordinal);
        var path = compact.IndexOfAny(['/', '?', '#']);
        if (colon < 0 || (path >= 0 && path < colon))
            return true;
        return compact[..colon].ToLowerInvariant() is "http" or "https" or "mailto";
    }

    /// <summary>
    ///     Attribute set by Markdig's "{key=value}" syntax kept at rendering: identifier, class, data-* and aria-* only; neither
    ///     "onclick", nor "style", nor "href" (script or hijacked link in the Help page).
    /// </summary>
    public static bool IsSafeAttribute(string? name) =>
        name is not null && (name.Equals("id", StringComparison.OrdinalIgnoreCase) || name.Equals("class", StringComparison.OrdinalIgnoreCase)
                             || SafeAttributeRegex().IsMatch(name));

    /// <summary>Site address written in the documentation (examples to copy, like the MCP server command).</summary>
    public const string DocumentedSiteAddress = "https://wilco.example.com";

    /// <summary>Help page rendered with the address of the visited site (demo, lab, production) in place of the one written in docs/.</summary>
    public static string WithSiteAddress(string html, string baseUri) =>
        html.Replace(DocumentedSiteAddress, System.Net.WebUtility.HtmlEncode(baseUri.TrimEnd('/')), StringComparison.Ordinal);

    /// <summary>Page targeted by a "page.md" or "./page.md#anchor" link ("README" included), or null for any other link.</summary>
    public static string? PageOf(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return null;
        var match = PageLinkRegex().Match(Relative(url));
        return match.Success ? match.Groups["slug"].Value : null;
    }

    /// <summary>
    ///     Link without "./" or "../": a docs/en page cites the images ("../images/x.png") and the untranslated pages
    ///     ("../page.md") of the parent folder, to be read as is on GitLab; the application serves them at the same address.
    ///     "../README.md" remains the README of the repository, seen from docs/.
    /// </summary>
    private static string Relative(string url) =>
        url.StartsWith("./", StringComparison.Ordinal) ? url[2..]
        : url.StartsWith("../", StringComparison.Ordinal) && !url.AsSpan(3).StartsWith("README", StringComparison.OrdinalIgnoreCase) ? url[3..]
        : url;

    /// <summary>Valid page name (docs/{slug}.md file): lowercase letters, digits and hyphens.</summary>
    public static bool IsSlug(string? slug) => slug is not null && SlugRegex().IsMatch(slug);

    /// <summary>Valid image (docs/images/{name}): no path, image extensions only.</summary>
    public static bool IsImage(string? file) => file is not null && ImageRegex().IsMatch(file);

    [GeneratedRegex(@"^(?<slug>[A-Za-z0-9-]+)\.md(?<anchor>#[A-Za-z0-9_-]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PageLinkRegex();

    [GeneratedRegex("^(data|aria)-[a-z0-9-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeAttributeRegex();

    [GeneratedRegex("^[a-z0-9-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"^[a-z0-9-]{1,80}\.(png|jpg|jpeg|svg|gif)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageRegex();
}
