using System.Collections.Concurrent;
using System.Globalization;

namespace Entities.Localization;

/// <summary>
///     Value computed once per language: a catalog whose labels come from Messages (palette, widgets, functions…)
///     follows the person's language instead of keeping that of the first call.
/// </summary>
public sealed class PerLanguage<T>(Func<T> build) where T : class
{
    private readonly ConcurrentDictionary<string, T> _Values = new(StringComparer.Ordinal);

    // The application name is part of the key: once renamed, its texts no longer keep the old name.
    public T Value => _Values.GetOrAdd(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName + "\n" + AppIdentity.Name, _ => build());
}
