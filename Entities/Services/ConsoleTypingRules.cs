namespace Entities.Services;

/// <summary>
///     "Type" of the clipboard in the VNC console: the text becomes keystrokes (X11 keysyms for noVNC),
///     without Enter at the end.
/// </summary>
public static class ConsoleTypingRules
{
    private const int Return = 0xff0d;
    private const int Tab = 0xff09;

    /// <summary>
    ///     Keysyms to send, one keystroke each: Latin-1 character = its code, other character = 0x01000000 + Unicode code, line break =
    ///     Enter, tab = Tab. Trailing line breaks are removed (the person validates themselves); "\r\n" counts as one.
    /// </summary>
    public static IReadOnlyList<int> Keysyms(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var keys = new List<int>(text.Length);
        foreach (var rune in text.TrimEnd('\r', '\n').EnumerateRunes())
        {
            var value = rune.Value;
            if (value == '\r')
                continue;
            keys.Add(value switch
            {
                '\n' => Return,
                '\t' => Tab,
                < 0x20 or (>= 0x7f and < 0xa0) => 0, // other control characters: ignored below
                < 0x7f or (>= 0xa0 and <= 0xff) => value,
                _ => 0x01000000 + value
            });
        }

        keys.RemoveAll(k => k == 0);
        return keys;
    }
}
