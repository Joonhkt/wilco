using System.Globalization;

namespace Entities.Localization;

/// <summary>
///     Text written at the time it is rendered, in the current language: an event title recorded once, then rendered in the
///     language of each recipient. An already written text (<c>string</c>) converts as is. Equality: the rendered text.
/// </summary>
public sealed class LocalText : IEquatable<LocalText>
{
    private readonly Func<string> _Render;

    public LocalText(Func<string> render) => _Render = render ?? throw new ArgumentNullException(nameof(render));

    /// <summary>Format read at rendering time (<c>() => Messages.Xxx</c>), values inserted in the rendering culture.</summary>
    public static LocalText Format(Func<string> format, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new LocalText(() => string.Format(CultureInfo.CurrentCulture, format(), args));
    }

    public static implicit operator LocalText(string text) => new(() => text);

    public override string ToString() => _Render();

    /// <summary>The text rendered in each language ("fr", "en"): for a DTO written once, then read in each person's language.</summary>
    public IReadOnlyDictionary<string, string> InEachLanguage() =>
        Languages.All.ToDictionary(l => l, l => LanguageScope.Render(l, _Render), StringComparer.Ordinal);

    public bool Equals(LocalText? other) => other is not null && string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is LocalText other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
}
