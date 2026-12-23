using Entities.Models;

namespace Entities.Services;

/// <summary>Outcome of an attempt to open a console mode, as seen by the browser.</summary>
public enum ConsoleAttempt
{
    /// <summary>First image (VNC) or first byte (terminal) received: the mode holds.</summary>
    Ready,

    /// <summary>Refusal (vncproxy, termproxy) or WebSocket closed before the first image / first byte: move to the next mode.</summary>
    Failed,

    /// <summary>Nothing arrived within the delay, but nothing dropped either.</summary>
    Waiting
}

/// <summary>
///     Automatic console (pure core, tested): which mode to open first, which as fallback, when to switch. The best first:
///     a container opens its terminal (termproxy, xterm.js) and keeps VNC as fallback; a VM opens its VNC, with the serial terminal as
///     fallback if it has a <c>serial0</c>; a VM whose display is the serial port (<c>vga: serial0</c>) opens the terminal first.
///     A choice by the person ("VNC" or "Terminal") forces that mode alone, without fallback.
/// </summary>
public static class ConsoleModeRules
{
    /// <summary>The VM has a serial port (<c>serial0</c> in its configuration, whatever its value: socket, path).</summary>
    public static bool HasSerial(string? serial0) => !string.IsNullOrWhiteSpace(serial0);

    /// <summary>
    ///     The VM display is its serial port (<c>vga: serial0</c>, or <c>type=serial0,…</c>): VNC shows nothing there. Also used
    ///     by cloud images, whose template sets <c>serial0: socket</c> and <c>vga: serial0</c>.
    /// </summary>
    public static bool VgaIsSerial(string? vga)
    {
        if (string.IsNullOrWhiteSpace(vga))
            return false;
        var first = vga.Split(',', StringSplitOptions.TrimEntries)[0];
        if (first.StartsWith("type=", StringComparison.Ordinal))
            first = first["type=".Length..];
        return first.StartsWith("serial", StringComparison.Ordinal);
    }

    /// <summary>Modes the person can choose for this machine: both for a container, the terminal of a VM only with a serial port.</summary>
    public static IReadOnlyList<ConsoleMode> Available(GuestType type, bool hasSerial) =>
        type == GuestType.Lxc || hasSerial ? [ConsoleMode.Vnc, ConsoleMode.Terminal] : [ConsoleMode.Vnc];

    /// <summary>
    ///     Modes to try, in order. <paramref name="forced" />: the person's choice, alone (ignored if it does not exist for this
    ///     machine: the automatic list is returned).
    /// </summary>
    public static IReadOnlyList<ConsoleMode> Order(GuestType type, bool hasSerial, bool vgaIsSerial, ConsoleMode? forced = null)
    {
        var available = Available(type, hasSerial);
        if (forced is { } wanted && available.Contains(wanted))
            return [wanted];
        if (available.Count == 1)
            return available;
        return type == GuestType.Lxc || vgaIsSerial ? [ConsoleMode.Terminal, ConsoleMode.Vnc] : [ConsoleMode.Vnc, ConsoleMode.Terminal];
    }

    /// <summary>The next mode of the list after <paramref name="failed" /> (already tried), null if none is left.</summary>
    public static ConsoleMode? Next(IReadOnlyList<ConsoleMode> order, ConsoleMode failed)
    {
        var index = -1;
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == failed)
                index = i;
        }

        return index >= 0 && index + 1 < order.Count ? order[index + 1] : null;
    }

    /// <summary>
    ///     Verdict at the end of the opening delay. VNC must have shown a first image. A silent serial terminal (nothing to display before
    ///     the first keystroke) has no byte to show: it holds as long as its WebSocket stayed open.
    /// </summary>
    public static ConsoleAttempt OnDelayElapsed(ConsoleMode mode, bool socketOpen) =>
        mode == ConsoleMode.Terminal && socketOpen ? ConsoleAttempt.Ready : ConsoleAttempt.Failed;
}
