namespace Entities.Services;

/// <summary>
///     Display delay of the live curves: the server reads Proxmox at its pace (Settings › Interface › Live); each person
///     can slow down what they see (1, 2, 3, 5 or 10 s), never speed it up beyond the reading. Choice kept per browser.
/// </summary>
public static class LiveRhythm
{
    private static readonly TimeSpan _MinimumWait = TimeSpan.FromMilliseconds(250);

    public static IReadOnlyList<int> Allowed { get; } = [1, 2, 3, 5, 10];

    /// <summary>Known choice, null otherwise.</summary>
    public static int? Normalize(int? seconds) => seconds is { } value && Allowed.Contains(value) ? value : null;

    /// <summary>Known choice read in the browser storage ("5"), null otherwise.</summary>
    public static int? Parse(string? text) =>
        int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? Normalize(value) : null;

    /// <summary>Offered choices: those that do not go faster than the server reading.</summary>
    public static IReadOnlyList<int> Choices(int serverSeconds) => [.. Allowed.Where(s => s >= serverSeconds)];

    /// <summary>Displayed delay: that of the person, without ever going under that of the server.</summary>
    public static int Effective(int? chosen, int serverSeconds) => Math.Max(Normalize(chosen) ?? serverSeconds, serverSeconds);

    /// <summary>
    ///     Wait before the next reading: the pace minus the time the reading has just taken, so that the reading lands at each
    ///     interval. Reading longer than the pace: a short respite (at most 250 ms) and the next one starts, never two at the same time.
    /// </summary>
    public static TimeSpan Wait(int rhythmSeconds, TimeSpan taken)
    {
        var rest = TimeSpan.FromSeconds(Math.Max(1, rhythmSeconds)) - taken;
        return rest > _MinimumWait ? rest : _MinimumWait;
    }

    /// <summary>
    ///     Does a reading redraw the curves? Never in a hidden tab (it is kept, coming back redraws once);
    ///     otherwise in due time, or right away when the datacenter no longer answers.
    /// </summary>
    public static bool Redraw(bool paused, bool due, bool reachable) => !paused && (due || !reachable);

    /// <summary>Does a reading received at <paramref name="now" /> redraw, after the last drawing (half a second of margin on network jitter)?</summary>
    public static bool Due(DateTimeOffset? lastDrawn, DateTimeOffset now, int seconds) =>
        lastDrawn is not { } last || now - last >= TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(500);
}
