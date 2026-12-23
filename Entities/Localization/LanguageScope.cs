using System.Globalization;

namespace Entities.Localization;

/// <summary>
///     Current language, for the duration of a rendering: culture of the texts (<c>Messages</c>, <c>T(...)</c>) and of the formats (dates,
///     numbers), restored at the end. Used to write a mail or a notification in its recipient's language.
/// </summary>
public sealed class LanguageScope : IDisposable
{
    private readonly CultureInfo _Culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _UiCulture = CultureInfo.CurrentUICulture;

    public LanguageScope(string? language)
    {
        var culture = Languages.CultureOf(language);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _Culture;
        CultureInfo.CurrentUICulture = _UiCulture;
    }

    /// <summary>Rendering in the given language; the previous culture is restored, even if the rendering throws.</summary>
    public static T Render<T>(string? language, Func<T> render)
    {
        ArgumentNullException.ThrowIfNull(render);
        using var _ = new LanguageScope(language);
        return render();
    }

    /// <summary>
    ///     True in at least one language: reads back a stored text (step or subtask label) by comparing it with the template formatted in the
    ///     same language. In the language that wrote it, the stored text is rendered as is: the comparison no longer depends on the reader's
    ///     language (two templates with the same translation no longer cause one to be lost).
    /// </summary>
    public static bool InAnyLanguage(Func<bool> test)
    {
        ArgumentNullException.ThrowIfNull(test);
        return Languages.All.Any(l => Render(l, test));
    }
}
