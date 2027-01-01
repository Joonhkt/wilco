using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Output of a command run in a VM or a container: text (bounded), exit code (null: unreadable), truncated or not.</summary>
public sealed record GuestCommandOutput(string Text, int? ExitCode, bool Truncated)
{
    /// <summary>Code 124: maximum duration reached (timeout on the node, or QEMU agent that did not finish in time).</summary>
    public bool TimedOut => Launched && ExitCode == GuestCommandRules.TimeoutExitCode;

    /// <summary>
    ///     Did the command start? No if the script refused beforehand (guest absent from this node, migrated meanwhile; silent QEMU agent):
    ///     a failure, never a command exit code.
    /// </summary>
    public bool Launched { get; init; } = true;
}

/// <summary>
///     Free command run in a VM (QEMU agent) or a container (pct exec) through the SSH key, "guest-run": pure core, tested. The command is
///     never interpreted by the node: it goes as base 64 in a validated argument
///     (<c>ct|vm&lt;n°&gt;:&lt;s&gt;:&lt;octets&gt;:&lt;base64&gt;</c>), the script decodes it into a variable passed as a single argument to
///     <c>/bin/sh -c</c> in the guest (encoded PowerShell for a Windows VM). Hard bounds of the script; the adjustable limits are in
///     <see cref="Settings.GuestCommandSettings" />.
/// </summary>
public static partial class GuestCommandRules
{
    /// <summary>Prefix of the target of a free command in a passkey-signed scope: "commande/" then <see cref="Fingerprint" />.</summary>
    public const string FingerprintTargetPrefix = "commande/";

    /// <summary>
    ///     Fingerprint of a free command (lowercase hexadecimal SHA-256 of the UTF-8 text, as typed): the interface has the passkey sign it,
    ///     the connector recomputes it from the received command; a command differing by a single character is not covered.
    /// </summary>
    public static string Fingerprint(string command) => TextRules.Sha256Hex(command);

    /// <summary>
    ///     Command on one line for the person who approves it: line break shown "⏎", any other invisible character (control, writing direction,
    ///     zero width, special space) shown by its code; nothing is cut or hidden.
    /// </summary>
    public static string Readable(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var text = new StringBuilder(command.Length);
        foreach (var rune in command.EnumerateRunes())
            if (rune.Value == '\n')
                text.Append(" ⏎ ");
            else if (rune.Value != ' ' && Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                         or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
                text.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X4}}}");
            else
                text.Append(rune);
        return text.ToString();
    }

    /// <summary>Script version that knows "guest-run".</summary>
    public const int Since = 39;

    /// <summary>Hard bounds, also checked by the node script.</summary>
    public const int MaxSeconds = 600;

    public const int MaxOutputBytes = 1048576;
    public const int MaxCommandBytes = 8192;

    /// <summary>Maximum length of the argument (command of <see cref="MaxCommandBytes" /> bytes in base 64, plus the header).</summary>
    public const int MaxArgument = 11000;

    public const int TimeoutExitCode = 124;
    public const string ExitMarker = "wilco-exit=";
    public const string BytesMarker = "wilco-bytes=";
    public const string LaunchedMarker = "wilco-launched=";

    /// <summary>Margin of the API-side timeout beyond the maximum duration (QEMU agent: 10 s more, then 5 s before killing).</summary>
    public const int MarginSeconds = 30;

    /// <summary>API-side timeout of a command of <paramref name="seconds" />: the remote one (timeout) decides, the output and code 124 come back.</summary>
    public static TimeSpan ApiDeadline(long seconds) => TimeSpan.FromSeconds(Math.Max(1, seconds) + MarginSeconds);

    /// <summary>Timeout of the call from the interface to the API: beyond the API's one for the longest command allowed.</summary>
    public static TimeSpan WebDeadline => ApiDeadline(MaxSeconds) + TimeSpan.FromSeconds(MarginSeconds);

    /// <summary>Command stopped by its maximum duration: API timeout exceeded, or code 124 returned by the remote timeout.</summary>
    public static bool TimedOut(bool apiDeadlinePassed, int? exitCode) => apiDeadlinePassed || exitCode == TimeoutExitCode;

    /// <summary>Code 3 (guest absent from this node) or 125 (silent QEMU agent) with "wilco-launched=0": nothing was run.</summary>
    public const int NotOnNodeExitCode = 3;

    [GeneratedRegex("^(ct|vm)[1-9][0-9]{2,8}:[1-9][0-9]{0,2}:[1-9][0-9]{0,6}:[A-Za-z0-9+/]+={0,2}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ArgumentPattern();

    /// <summary>Reason why a command is refused before anything is run; null if it can go.</summary>
    public static string? Problem(string? command, long maxBytes)
    {
        if (string.IsNullOrWhiteSpace(command))
            return Messages.GuestCommand_Empty;
        if (command.Contains('\0', StringComparison.Ordinal))
            return Messages.GuestCommand_Invalid;
        var limit = Math.Clamp(maxBytes, 1, MaxCommandBytes);
        return Encoding.UTF8.GetByteCount(command) > limit
            ? string.Format(CultureInfo.CurrentCulture, Messages.GuestCommand_TooLong, limit)
            : null;
    }

    /// <summary>Start of <paramref name="text" /> fitting in <paramref name="maxBytes" /> UTF-8 bytes (hard bound as a ceiling), never cut in the middle of a character.</summary>
    public static string TruncateUtf8(string text, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Utf8Head(text, (int)Math.Clamp(maxBytes, 1, MaxCommandBytes));
    }

    /// <summary>End of <paramref name="text" /> fitting in <paramref name="limit" /> UTF-8 bytes (log: the last lines), never cut in the middle of a character.</summary>
    public static string Utf8Tail(string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= limit)
            return text;
        var bytes = 0;
        var start = text.Length;
        while (start > 0)
        {
            var step = char.IsLowSurrogate(text[start - 1]) && start > 1 ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(start - step, step));
            if (bytes + size > limit)
                break;
            bytes += size;
            start -= step;
        }

        return text[start..];
    }

    /// <summary>Start of <paramref name="text" /> fitting in <paramref name="limit" /> UTF-8 bytes, never cut in the middle of a character.</summary>
    public static string Utf8Head(string text, int limit)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= limit)
            return text;
        var bytes = 0;
        var end = 0;
        while (end < text.Length)
        {
            var step = char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(text.AsSpan(end, step));
            if (bytes + size > limit)
                break;
            bytes += size;
            end += step;
        }

        return text[..end];
    }

    /// <summary>Argument of "guest-run"; null if the target or the command is out of bounds (nothing is sent then).</summary>
    public static string? Argument(GuestType type, int vmId, long seconds, long maxOutput, string command)
    {
        if (vmId is < 100 or > 999_999_999 || Problem(command, MaxCommandBytes) is not null)
            return null;
        var place = type == GuestType.Lxc ? "ct" : "vm";
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
        var argument = string.Create(CultureInfo.InvariantCulture,
            $"{place}{vmId}:{Math.Clamp(seconds, 1, MaxSeconds)}:{Math.Clamp(maxOutput, 1, MaxOutputBytes)}:{b64}");
        return IsArgument(argument) ? argument : null;
    }

    /// <summary>
    ///     Guest targeted by the argument ("qemu/104", "lxc/201", the form of the targets of a passkey scope); null if it is unreadable: the
    ///     signed scope of a free command also carries its VM, the connector reads it again here.
    /// </summary>
    public static string? GuestOf(string? wire)
    {
        var argument = wire?.Split(' ') is { Length: > 0 } parts ? parts[^1] : null;
        if (!IsArgument(argument))
            return null;
        var head = argument!.Split(':')[0];
        return (head.StartsWith("ct", StringComparison.Ordinal) ? "lxc/" : "qemu/") + head[2..];
    }

    /// <summary>Lines of an output (for the audit, which never keeps the text): 0 if empty.</summary>
    public static int LineCount(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : text.TrimEnd('\n').Split('\n').Length;

    /// <summary>Is the argument accepted (same rule as the script)?</summary>
    public static bool IsArgument(string? argument) =>
        argument is not null && argument.Length <= MaxArgument && ArgumentPattern().IsMatch(argument);

    /// <summary>Maximum output size carried by the argument (or the "guest-run &lt;argument&gt;" line); null if it is unreadable.</summary>
    public static int? MaxOutputOf(string? wire) => Field(wire, 2);

    /// <summary>Maximum duration carried by the argument; null if it is unreadable.</summary>
    public static int? SecondsOf(string? wire) => Field(wire, 1);

    private static int? Field(string? wire, int index)
    {
        var argument = wire?.Split(' ') is { Length: > 0 } parts ? parts[^1] : null;
        if (!IsArgument(argument))
            return null;
        var fields = argument!.Split(':');
        return int.Parse(fields[index], CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Output returned by the script: the text (at most <paramref name="maxBytes" /> bytes), then the "wilco-launched=0|1",
    ///     "wilco-bytes=&lt;octets reçus&gt;" and "wilco-exit=&lt;code&gt;" lines. Truncation is read from the bytes received, never from the
    ///     decoded text (decoded binary output grows); without the count, the text is cut at the limit, on a character boundary.
    /// </summary>
    public static GuestCommandOutput ReadOutput(string? raw, int maxBytes)
    {
        var text = (raw ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        int? exit = null;
        long? received = null;
        var launched = true;
        while (true)
        {
            var cut = text.LastIndexOf('\n') + 1;
            var line = text[cut..];
            if (Marker(line, ExitMarker) is { } code)
                exit = (int)Math.Min(code, int.MaxValue);
            else if (Marker(line, BytesMarker) is { } bytes)
                received = bytes;
            else if (Marker(line, LaunchedMarker) is { } flag)
                launched = flag != 0;
            else
                break;
            text = cut == 0 ? "" : text[..(cut - 1)];
        }

        var limit = Math.Max(0, maxBytes);
        if (received is { } total)
            return new GuestCommandOutput(text, exit, total > limit) { Launched = launched };
        if (Encoding.UTF8.GetByteCount(text) <= limit)
            return new GuestCommandOutput(text, exit, false) { Launched = launched };
        var all = Encoding.UTF8.GetBytes(text);
        var end = limit;
        while (end > 0 && (all[end] & 0xC0) == 0x80)
            end--;
        return new GuestCommandOutput(Encoding.UTF8.GetString(all, 0, end), exit, true) { Launched = launched };
    }

    /// <summary>
    ///     The VM's QEMU agent refuses guest-exec ("Agent error: Command guest-exec has been disabled", qemu-ga with guest-exec in its blocked
    ///     list, as in AlmaLinux images): nothing ran in the VM, the cause is stated in French along with the remedy.
    /// </summary>
    public static bool ExecDisabled(string? output) =>
        output is not null && output.Contains("guest-exec", StringComparison.OrdinalIgnoreCase)
                           && output.Contains("disabled", StringComparison.OrdinalIgnoreCase)
                           && output.Contains("Agent error", StringComparison.OrdinalIgnoreCase);

    private static long? Marker(string line, string marker) =>
        line.StartsWith(marker, StringComparison.Ordinal)
        && long.TryParse(line[marker.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
