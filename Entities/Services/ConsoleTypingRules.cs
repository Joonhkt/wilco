using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     One key to press in the VNC console: its keysym, and its place on the keyboard (<c>KeyA</c>, null: keysym alone), with Shift or AltGr held.
/// </summary>
public sealed record KeyPress(int Keysym, string? Code = null, bool Shift = false, bool AltGr = false)
{
    /// <summary>Keysym that releases it.</summary>
    public int Release { get; init; } = Keysym;
}

/// <summary>Why nothing is typed.</summary>
public enum ConsoleTypingRefusal
{
    None,

    /// <summary>The API did not read which keyboard the VM has.</summary>
    UnreadLayout,

    /// <summary>Keyboard without a table here.</summary>
    UnknownLayout,

    /// <summary>At least one character has no sure key: <see cref="ConsoleTypingPlan.Missing" />.</summary>
    MissingKeys
}

/// <summary>Keys to press, or the refusal: never a part of the text.</summary>
public sealed record ConsoleTypingPlan(IReadOnlyList<KeyPress> Keys, ConsoleTypingRefusal Refusal = ConsoleTypingRefusal.None)
{
    /// <summary>Characters without a sure key, each once, sorted: neither their number nor their place in the text.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];
}

/// <summary>
///     "Paste" in the VNC console: the text becomes key presses, without Enter at the end. The screen of a VM goes through QEMU, which only
///     knows keys: a character sent alone loses its Shift or its AltGr ("A" arrives as "a"). Real keys are pressed, those of the keyboard set in the VM.
/// </summary>
public static class ConsoleTypingRules
{
    private const int Return = 0xff0d;
    private const int Tab = 0xff09;

    private static readonly KeyPress _Space = new(' ', "Space");

    /// <summary>Keys to press for <paramref name="text" />; a single character without a sure key, and nothing is typed.</summary>
    public static ConsoleTypingPlan Plan(string? text, ConsoleKeyboard? keyboard)
    {
        if (keyboard is { ByKeysym: true })
            return new ConsoleTypingPlan([.. Keysyms(text).Select(k => new KeyPress(k))]);
        if (keyboard?.Layout is not { } name)
            return new ConsoleTypingPlan([], ConsoleTypingRefusal.UnreadLayout);
        if (KeyboardLayouts.Find(name) is not { } layout)
            return new ConsoleTypingPlan([], ConsoleTypingRefusal.UnknownLayout);

        var keys = new List<KeyPress>();
        var missing = new SortedSet<Rune>();
        foreach (var rune in (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n').Normalize().EnumerateRunes())
        {
            var pressed = rune.Value switch
            {
                '\n' => [new KeyPress(Return, "Enter")],
                '\t' => [new KeyPress(Tab, "Tab")],
                ' ' => [_Space],
                // An accent that joins no letter (x\u0302): its dead key would put it on the next one.
                _ when Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.NonSpacingMark => null,
                <= char.MaxValue => Keys((char)rune.Value, layout, keyboard.Windows),
                _ => null
            };
            if (pressed is null)
                missing.Add(rune);
            else
                keys.AddRange(pressed);
        }

        return missing.Count == 0
            ? new ConsoleTypingPlan(keys)
            : new ConsoleTypingPlan([], ConsoleTypingRefusal.MissingKeys) { Missing = [.. missing.Select(Name)] };
    }

    /// <summary>
    ///     Keysyms of a screen that does not go through QEMU (container, serial port), one each: Latin-1 character = its code, other character =
    ///     0x01000000 + Unicode code, line break = Enter, tab = Tab. Trailing line breaks are removed (the person validates themselves).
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

    /// <summary>Key of the character, or its dead key then the letter (space for the accent alone); null: no sure key.</summary>
    private static KeyPress[]? Keys(char character, KeyboardLayout layout, bool? windows)
    {
        if (layout.Key(character, windows) is { } direct)
            return [direct];
        // Accent alone: only those that a dead key followed by a space gives everywhere (¨ and ´ then give a quotation mark under Linux).
        var (letter, accent) = character switch
        {
            '`' => (' ', '\u0300'),
            '^' => (' ', '\u0302'),
            '~' => (' ', '\u0303'),
            <= '\u00ff' when character.ToString().Normalize(NormalizationForm.FormD) is [var plain, var mark] => (plain, mark),
            _ => default
        };
        return accent != default && layout.Key(accent, windows) is { } dead && (letter == ' ' ? _Space : layout.Key(letter, windows)) is { } then ? [dead, then] : null;
    }

    /// <summary>The character itself, its code if it does not show (no-break space, control character).</summary>
    private static string Name(Rune rune) =>
        Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.NonSpacingMark
            ? $"U+{rune.Value:X4}"
            : rune.ToString();
}
