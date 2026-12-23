using System.Globalization;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>
///     Characters refused in a name read as is in lists and the audit (API keys, schedules): controls, writing-direction marks and
///     isolates (the name would display backwards), zero-width space. Joiners (ZWJ of composed emojis, Persian ZWNJ) remain allowed.
/// </summary>
public static class HiddenCharacters
{
    /// <summary>True if <paramref name="c" /> is refused in a name.</summary>
    public static bool Is(char c) =>
        char.GetUnicodeCategory(c) == UnicodeCategory.Control
        || c is '\u200B' or '\u200E' or '\u200F' or '\u061C' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>True if <paramref name="text" /> contains at least one refused character.</summary>
    public static bool In(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Any(Is);
    }

    /// <summary>
    ///     Shared rule of every entered name (rights, roles, groups, walls, profiles, connections…): refused if it carries a control or a
    ///     change of writing direction. The message to show, or null (empty or clean name: length is left to the field's rule).
    /// </summary>
    public static string? NameError(string? name) => name is not null && In(name) ? Messages.Validation_NameHiddenCharacters : null;
}
