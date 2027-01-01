using Entities.Models;

namespace Entities.Services;

/// <summary>
///     One keyboard: what each key of <see cref="KeyboardLayouts.Codes" /> gives alone, with Shift, and with AltGr under Linux then Windows.
///     Space: nothing sure there. A combining accent (<c>\u0302</c>): dead key. SpacingDeadKeys: the keymap of QEMU names the
///     dead keys of this keyboard by their accent alone ("^" and not "dead_circumflex"). Detours: pairs, a character then another one of the
///     same key, which QEMU must be given instead: its keymap first finds the character on a key that is empty under Windows.
/// </summary>
public sealed record KeyboardLayout(string Plain, string Shift, string LinuxAltGr, string WindowsAltGr, bool SpacingDeadKeys = false, string Detours = "")
{
    /// <summary>
    ///     Key that gives <paramref name="character" />; null: none. <paramref name="windows" /> null (system not known): only a key that is the
    ///     same under both.
    /// </summary>
    internal KeyPress? Key(char character, bool? windows)
    {
        if (Plain.IndexOf(character, StringComparison.Ordinal) is >= 0 and var plain)
            return Press(plain);
        if (Shift.IndexOf(character, StringComparison.Ordinal) is >= 0 and var shift)
            return Press(shift, shifted: true);
        // The same key under both first: right even if the system set in the VM is not the one that runs.
        for (var i = 0; i < LinuxAltGr.Length; i++)
            if (LinuxAltGr[i] == character && WindowsAltGr[i] == character)
                return Press(i, altGr: true);
        return windows is { } known && (known ? WindowsAltGr : LinuxAltGr).IndexOf(character, StringComparison.Ordinal) is >= 0 and var altGr
            ? Press(altGr, altGr: true)
            : null;

        // Released by its character alone: QEMU does not find again a key pressed through its Shift or AltGr character, and would leave it down.
        KeyPress Press(int place, bool shifted = false, bool altGr = false) =>
            new(Keysym(Detours.Chunk(2).FirstOrDefault(d => d[0] == character) is [_, var instead] ? instead : character), KeyboardLayouts.Codes[place], shifted, altGr)
                { Release = Keysym(Plain[place]) };
    }

    /// <summary>
    ///     X11 name of the key. QEMU reads it, and not the place of the key, as soon as the VM or the datacenter has a "keyboard" (option -k):
    ///     its keymap must lead from it to that place.
    /// </summary>
    private int Keysym(char character) => character switch
    {
        '\u0300' => SpacingDeadKeys ? '`' : 0xfe50,
        '\u0301' => SpacingDeadKeys ? '\u00b4' : 0xfe51,
        '\u0302' => SpacingDeadKeys ? '^' : 0xfe52,
        '\u0303' => SpacingDeadKeys ? '~' : 0xfe53,
        '\u0306' => 0xfe55,
        '\u0308' => SpacingDeadKeys ? '\u00a8' : 0xfe57,
        _ => character // Latin-1: its code; the euro sign too (0x20ac)
    };
}

/// <summary>
///     Keyboards that "Paste" can type on, named like the "keyboard" option of Proxmox. Read from the xkb files (Linux) and from the
///     Microsoft keyboards (Windows), then played through the keymaps of QEMU. Under Linux, the default variant, and for "fr" only what it
///     shares with "latin9"; a variant without dead keys is not known to Proxmox.
/// </summary>
public static class KeyboardLayouts
{
    /// <summary>Keyboard supposed when neither the VM nor the datacenter names one.</summary>
    public const string Default = "en-us";

    /// <summary>Place of each character of the tables (<c>KeyboardEvent.code</c>): the four rows of the keyboard, from left to right.</summary>
    internal static readonly string[] Codes =
    [
        "Backquote", "Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8", "Digit9", "Digit0", "Minus", "Equal",
        "KeyQ", "KeyW", "KeyE", "KeyR", "KeyT", "KeyY", "KeyU", "KeyI", "KeyO", "KeyP", "BracketLeft", "BracketRight",
        "KeyA", "KeyS", "KeyD", "KeyF", "KeyG", "KeyH", "KeyJ", "KeyK", "KeyL", "Semicolon", "Quote", "Backslash",
        "IntlBackslash", "KeyZ", "KeyX", "KeyC", "KeyV", "KeyB", "KeyN", "KeyM", "Comma", "Period", "Slash"
    ];

    private static readonly Dictionary<string, KeyboardLayout> _Layouts = new(StringComparer.Ordinal)
    {
        ["en-us"] = new(
            "`1234567890-=qwertyuiop[]asdfghjkl;'\\ zxcvbnm,./",
            "~!@#$%^&*()_+QWERTYUIOP{}ASDFGHJKL:\"| ZXCVBNM<>?",
            "                                                ",
            "                                                "),
        ["en-gb"] = new(
            "`1234567890-=qwertyuiop[]asdfghjkl;'#\\zxcvbnm,./",
            "¬!\"£$%^&*()_+QWERTYUIOP{}ASDFGHJKL:@~|ZXCVBNM<>?",
            "|   €  {[]}\\ @ e       \u0308\u0303         \u0301\u0302\u0300|          ",
            "    €                               \\           "),
        ["fr"] = new(
            " &é\"'(-è_çà)=azertyuiop\u0302$qsdfghjklmù*<wxcvbn,;:!",
            " 1234567890°+AZERTYUIOP\u0308£QSDFGHJKLM%µ>WXCVBN?./§",
            "  ~#{[| \\^@]}  €                     |          ",
            "  \u0303#{[|\u0300\\^@]}  €                                ", SpacingDeadKeys: true),
        ["fr-be"] = new(
            "²&é\"'(§è!çà)-azertyuiop\u0302$qsdfghjklmùµ<wxcvbn,;:=",
            "³1234567890°_AZERTYUIOP\u0308*QSDFGHJKLM%£>WXCVBN?./+",
            " |@#  ^{[{}\\ @ €       []         \u0301\u0301\u0300\\         \u0303",
            // Without its "\\" (AltGr on IntlBackslash): no character leads QEMU to that key with AltGr held.
            " |@#{[^  {}    €       []          \u0301\u0300          \u0303", Detours: "{ç[\u0302\u0301ù"),
        ["fr-ch"] = new(
            "§1234567890'\u0302qwertzuiopè\u0308asdfghjkléà$<yxcvbnm,.-",
            "°+\"*ç%&/()=?\u0300QWERTZUIOPü!ASDFGHJKLöä£>YXCVBNM;:_",
            " |@#   | ]}\u0301\u0303@ €       []         \u0301{}\\          ",
            "  @#   |   \u0301\u0303  €       []          {}\\          ", Detours: "|7]\u0308}\u0306"),
        ["de"] = new(
            "\u03021234567890ß\u0301qwertzuiopü+asdfghjklöä#<yxcvbnm,.-",
            "°!\"§$%&/()=?\u0300QWERTZUIOPÜ*ASDFGHJKLÖÄ'>YXCVBNM;:_",
            "       {[]}\\ @ €       \u0308~          \u0302 |          ",
            "       {[]}\\ @ €        ~            |          ", SpacingDeadKeys: true)
    };

    public static KeyboardLayout? Find(string name) => _Layouts.GetValueOrDefault(name);

    public static IReadOnlyCollection<string> Names => _Layouts.Keys;

    /// <summary>
    ///     Keyboard of a guest's VNC screen: the one of the VM, otherwise of the datacenter, otherwise <see cref="Default" />. A container and a VM
    ///     shown on its serial port do not go through QEMU. <paramref name="config" /> null, or a datacenter not read (or whose options are
    ///     hidden from the token) when it is needed: unknown.
    /// </summary>
    public static ConsoleKeyboard Of(GuestType type, IReadOnlyDictionary<string, string>? config, bool datacenterRead, string? datacenterKeyboard)
    {
        if (type == GuestType.Lxc || ConsoleModeRules.VgaIsSerial(config?.GetValueOrDefault("vga")))
            return new ConsoleKeyboard { ByKeysym = true };
        if (config is null)
            return new ConsoleKeyboard();
        var osType = config.GetValueOrDefault("ostype");
        return new ConsoleKeyboard
        {
            Layout = TextRules.NullIfBlank(config.GetValueOrDefault("keyboard")) ?? (datacenterRead ? TextRules.NullIfBlank(datacenterKeyboard) ?? Default : null),
            Windows = osType is "l24" or "l26" ? false : OsFamilies.IsWindowsType(osType ?? "") ? true : null
        };
    }
}
