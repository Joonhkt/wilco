using System.Globalization;
using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Ceph "Clean up alerts" (pure core): only the alerts about past crashes (RECENT_CRASH, RECENT_MGR_MODULE_CRASH)
///     are cleaned up, by archiving the crashes (<c>ceph crash archive</c>); any other alert (OSD down, degraded PGs…) stays, with its reason,
///     never hidden. Reads the output of "ceph-crash-list" (<see cref="NodeSshCommand.CephCrashList" />).
/// </summary>
public static class CephCrashRules
{
    private const string EndMarker = "crash-end";

    /// <summary>Alerts that archiving a crash clears: a recent crash of a daemon, or of a manager module.</summary>
    public static bool IsPastCheck(string? code) => code is "RECENT_CRASH" or "RECENT_MGR_MODULE_CRASH";

    /// <summary>The alerts that are not past crashes, in Ceph's order: what remains after the cleanup, muted ones included.</summary>
    public static IReadOnlyList<CephCheckDto> Remaining(IEnumerable<CephCheckDto> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return [.. checks.Where(c => !IsPastCheck(c.Code))];
    }

    /// <summary>
    ///     Crashes read from the answer of "ceph-crash-list" (JSON of <c>ceph crash ls-new -f json</c> between "crash-begin" and "crash-end"),
    ///     from most recent to oldest; an invalid identifier is ignored (never sent to the script), an unreadable output gives nothing.
    /// </summary>
    public static IReadOnlyList<CephCrashDto> Parse(string? output)
    {
        var lines = (output ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var begin = Array.FindIndex(lines, l => l.TrimEnd() == "crash-begin");
        if (begin < 0)
            return [];
        // Marker stuck to the last line when the reading was cut without a line break (old script): it is searched for at the end of the line.
        var end = Array.FindIndex(lines, begin + 1, l => l.TrimEnd().EndsWith(EndMarker, StringComparison.Ordinal));
        if (end < 0)
            return [];
        try
        {
            var tail = lines[end].TrimEnd()[..^EndMarker.Length];
            using var document = JsonDocument.Parse(string.Join('\n', lines[(begin + 1)..end].Append(tail)));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return [];
            var crashes = new List<CephCrashDto>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (Text(item, "crash_id") is not { } id || !NodeSshRules.IsCrashId(id))
                    continue;
                var at = Text(item, "timestamp") is { } stamp && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                    ? parsed
                    : (DateTimeOffset?)null;
                crashes.Add(new CephCrashDto { Id = id, Daemon = Text(item, "entity_name") ?? Text(item, "process_name") ?? "?", Node = Text(item, "utsname_hostname") ?? "", At = at });
            }

            return [.. crashes.OrderByDescending(c => c.At ?? DateTimeOffset.MinValue).ThenByDescending(c => c.Id, StringComparer.Ordinal)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    ///     What will be archived: the requested crashes (those the window showed) that are still in the re-read list, never one more;
    ///     a crash that occurred since the window opened is not archived without having been seen.
    /// </summary>
    public static IReadOnlyList<CephCrashDto> ToArchive(IReadOnlyCollection<string> requested, IReadOnlyList<CephCrashDto> listed)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(listed);
        return [.. listed.Where(c => requested.Contains(c.Id, StringComparer.Ordinal))];
    }

    private static string? Text(JsonElement item, string name) =>
        JsonRead.Str(item, name) is { Length: > 0 } text ? text.Trim() : null;
}
