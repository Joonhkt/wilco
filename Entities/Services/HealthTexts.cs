using System.Globalization;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Language of the Health points (pure core, tested): Health runs in the background, with nobody behind it; each point is therefore
///     written in each language from the same readings (French in the database, the others in <see cref="HealthFindingDto.Texts" />), then
///     returned on reading in the viewer's language. Same idea as the connection badges, read again in the person's language.
/// </summary>
public static class HealthTexts
{
    /// <summary>Language of the current person (request, circuit), "fr" or "en".</summary>
    public static string Current => Languages.Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages.French;

    /// <summary>The point written in French, its texts in the other languages next to it; <paramref name="build" /> only builds text.</summary>
    public static HealthFindingDto InEachLanguage(Func<HealthFindingDto> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var french = LanguageScope.Render(Languages.French, build);
        var texts = Others().ToDictionary(l => l, l => TextsOf(LanguageScope.Render(l, build)), StringComparer.Ordinal);
        return french with { Texts = texts };
    }

    /// <summary>
    ///     The points of a pure core written in French, the texts of the other languages next to them. A point not found at the same rank
    ///     (same check, same object) in a language keeps its French.
    /// </summary>
    public static IReadOnlyList<HealthFindingDto> InEachLanguage(Func<IEnumerable<HealthFindingDto>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var french = LanguageScope.Render(Languages.French, () => build().ToList());
        var others = Others().ToDictionary(l => l, l => LanguageScope.Render(l, () => build().ToList()), StringComparer.Ordinal);
        return
        [
            .. french.Select((finding, i) => finding with
            {
                Texts = others.Where(o => i < o.Value.Count && Same(finding, o.Value[i])).ToDictionary(o => o.Key, o => TextsOf(o.Value[i]), StringComparer.Ordinal)
            })
        ];
    }

    /// <summary>Lines written in French, then in each other language ("Checks not done").</summary>
    public static (IReadOnlyList<string> French, IReadOnlyDictionary<string, IReadOnlyList<string>> Others) Lines(IReadOnlyList<LocalText> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        IReadOnlyList<string> Render(string language) => LanguageScope.Render(language, () => lines.Select(l => l.ToString()).ToList());
        return (Render(Languages.French), Others().ToDictionary(l => l, Render, StringComparer.Ordinal));
    }

    /// <summary>The point in the given language (French texts if it is missing), without the texts of the other languages.</summary>
    public static HealthFindingDto InLanguage(HealthFindingDto finding, string language)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Texts is null)
            return finding;
        if (!finding.Texts.TryGetValue(language, out var texts))
            return finding with { Texts = null };
        return finding with
        {
            Category = texts.Category,
            Title = texts.Title,
            Detail = texts.Detail,
            Items = texts.Items.Count == finding.Items.Count
                ? [.. finding.Items.Zip(texts.Items, (item, text) => item with { Label = text.Label, Note = text.Note })]
                : finding.Items,
            Texts = null
        };
    }

    /// <summary>The block in the given language: its points and its "Checks not done".</summary>
    public static HealthSectionDto InLanguage(HealthSectionDto section, string language)
    {
        ArgumentNullException.ThrowIfNull(section);
        return section with
        {
            Findings = [.. section.Findings.Select(f => InLanguage(f, language))],
            Skipped = section.SkippedTexts?.GetValueOrDefault(language) ?? section.Skipped,
            SkippedTexts = null
        };
    }

    private static IEnumerable<string> Others() => Languages.All.Where(l => l != Languages.French);

    private static bool Same(HealthFindingDto a, HealthFindingDto b) =>
        a.Check == b.Check && a.Subject == b.Subject && a.Items.Count == b.Items.Count;

    private static HealthFindingTexts TextsOf(HealthFindingDto finding) => new()
    {
        Category = finding.Category,
        Title = finding.Title,
        Detail = finding.Detail,
        Items = [.. finding.Items.Select(i => new HealthItemTexts(i.Label, i.Note))]
    };
}
