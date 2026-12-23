namespace Entities.Services;

/// <summary>
///     Help language: in English, a page is read from docs/en/{page}.md, and falls back to docs/{page}.md as long as it is not
///     translated. Images stay in docs/images, shared by both languages.
/// </summary>
public static class DocsLanguage
{
    /// <summary>Folder of the English pages, under docs/.</summary>
    public const string EnglishFolder = "en";

    /// <summary>File to read for <paramref name="file" /> ("sante.md"): the English version if it exists, otherwise the French, otherwise null.</summary>
    public static string? PathOf(string root, string file, bool english, Func<string, bool> exists)
    {
        if (english && Path.Combine(root, EnglishFolder, file) is var translated && exists(translated))
            return translated;
        var french = Path.Combine(root, file);
        return exists(french) ? french : null;
    }

    /// <summary>Cache key of a page: the same page does not have the same rendering in both languages.</summary>
    public static string CacheKey(string slug, bool english) => english ? $"{EnglishFolder}:{slug}" : slug;
}
