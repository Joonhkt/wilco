using Entities.Models;

namespace Entities.Services;

/// <summary>Color of the row that My tasks shows, collapsed, for an operation that arrives or finishes.</summary>
public enum TrayTone
{
    /// <summary>Arrival: light blue background that fades back to the normal background.</summary>
    Arrival,

    /// <summary>Successful end: green, then collapse after a delay.</summary>
    Success,

    /// <summary>End with a warning: yellow, longer.</summary>
    Warning,

    /// <summary>Failed end: red, stays until clicked.</summary>
    Danger
}

/// <summary>Row shown by collapsed My tasks. <paramref name="Until" />: end of the display; null: stays until clicked.</summary>
public sealed record TrayAlert(string Key, TrayTone Tone, DateTimeOffset Since, DateTimeOffset? Until)
{
    /// <summary>The arrival is a row that fades on its own; only the end is classified as green, yellow or red.</summary>
    public bool IsEnd => Tone != TrayTone.Arrival;
}

/// <summary>Display delays of a My tasks row ("interface.mestaches.*" settings).</summary>
public sealed record TrayAlertDelays(TimeSpan Success, TimeSpan Warning)
{
    /// <summary>Time of an arrival row: 1 s of fading blue background, then the normal row for a moment before collapsing.</summary>
    public static readonly TimeSpan Arrival = TimeSpan.FromSeconds(5);

    /// <summary>An operation launched less than this ago is "arriving"; older (resumption, reconnection), it does not move.</summary>
    public static readonly TimeSpan FreshWindow = TimeSpan.FromSeconds(15);

    /// <summary>Display of an end: null for a failure (stays until clicked).</summary>
    public TimeSpan? Of(TrayTone tone) => tone switch
    {
        TrayTone.Success => Success,
        TrayTone.Warning => Warning,
        TrayTone.Arrival => Arrival,
        _ => null
    };
}

/// <summary>
///     Collapsed My tasks shows the row that arrives and the one that finishes (pure core, tested): on the arrival of an operation, its single
///     row (light blue); at its end, the same row in green (succeeded, brief), yellow (warning, longer) or red (failure, until clicked).
///     "Hide" collapses without remembering anything; "Ignore" removes the row and never shows it again. No extra toast or motion.
/// </summary>
public sealed class TaskTrayAlerts
{
    /// <summary>Rows shown at once; the others fit in "+ N".</summary>
    public const int MaxVisible = 3;

    private readonly Dictionary<string, TrayAlert> _Alerts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Seen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Active = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Quiet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Ignored = new(StringComparer.Ordinal);
    private bool _Seeded;

    /// <summary>Rows shown: the failure first, then the most recent.</summary>
    public IReadOnlyList<TrayAlert> Alerts =>
        [.. _Alerts.Values.OrderByDescending(a => a.Tone == TrayTone.Danger).ThenByDescending(a => a.Since)];

    public TrayAlert? Get(string key) => _Alerts.GetValueOrDefault(key);

    /// <summary>Earliest deadline among the rows that fade on their own; null if there is none.</summary>
    public DateTimeOffset? NextExpiry
    {
        get
        {
            var dates = _Alerts.Values.Where(a => a.Until is not null).Select(a => a.Until!.Value).ToList();
            return dates.Count > 0 ? dates.Min() : null;
        }
    }

    /// <summary>Tone of the end of a row: failure or interruption in red, warning or cancellation in yellow, the rest in green.</summary>
    public static TrayTone EndTone(TaskTrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Job is { } job)
            return job.State switch
            {
                JobState.Error or JobState.Interrupted => TrayTone.Danger,
                JobState.Warning or JobState.Cancelled => TrayTone.Warning,
                _ => TrayTone.Success
            };
        if (entry.Tasks.Any(t => t.State == TaskState.Error))
            return TrayTone.Danger;
        return entry.Tasks.Any(t => t.State == TaskState.Warning) ? TrayTone.Warning : TrayTone.Success;
    }

    /// <summary>
    ///     Updates the rows with the state of the entries. The first call (page load) shows nothing: what is already there does not move.
    ///     Then: a new running entry (that has just started) arrives; an entry that was running and no longer is finishes; a new entry
    ///     already finished (very short task) finishes too. A gone or ignored entry no longer has a row.
    ///     A "discreet" entry (<paramref name="quiet" />: hidden by the person) raises nothing on arrival; its end only raises a row
    ///     if it has not succeeded (a failure or a warning is always visible).
    /// </summary>
    /// <returns>True if the shown rows have changed.</returns>
    public bool Update(IReadOnlyList<TaskTrayEntry> entries, DateTimeOffset now, TrayAlertDelays delays, IReadOnlySet<string>? quiet = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(delays);
        var changed = false;
        var present = new HashSet<string>(entries.Select(TaskTrayGroups.Key), StringComparer.Ordinal);
        foreach (var gone in _Alerts.Keys.Where(k => !present.Contains(k)).ToList())
            changed |= _Alerts.Remove(gone);
        _Active.IntersectWith(present);
        _Quiet.IntersectWith(present);

        foreach (var entry in entries)
        {
            // Steps of a job not yet known: no row of their own (the job will have its own, only one, once known).
            if (!PopRules.RaisesPop(entry))
                continue;
            var key = TaskTrayGroups.Key(entry);
            var known = !_Seen.Add(key);
            var wasActive = _Active.Contains(key);
            if (entry.IsActive)
                _Active.Add(key);
            else
                _Active.Remove(key);
            if (entry.IsActive && quiet?.Contains(key) == true)
            {
                _Quiet.Add(key);
                continue;
            }

            if (!_Seeded || _Ignored.Contains(key))
                continue;
            var fresh = now - entry.LastActivity <= TrayAlertDelays.FreshWindow;
            if (entry.IsActive)
            {
                // Running again (next step of a job): the end shown is no longer true.
                if (_Alerts.TryGetValue(key, out var shown) && shown.IsEnd)
                    changed |= _Alerts.Remove(key);
                else if (!known && fresh)
                {
                    _Alerts[key] = new TrayAlert(key, TrayTone.Arrival, now, now + TrayAlertDelays.Arrival);
                    changed = true;
                }
            }
            else if ((known && wasActive) || (!known && fresh))
            {
                var tone = EndTone(entry);
                if (_Quiet.Remove(key) && tone == TrayTone.Success)
                    continue;
                _Alerts[key] = new TrayAlert(key, tone, now, delays.Of(tone) is { } delay ? now + delay : null);
                changed = true;
            }
        }

        _Seeded = true;
        return changed;
    }

    /// <summary>Removes the rows whose delay has passed; true if one was.</summary>
    public bool Expire(DateTimeOffset now)
    {
        var done = _Alerts.Values.Where(a => a.Until is { } until && until <= now).Select(a => a.Key).ToList();
        foreach (var key in done)
            _Alerts.Remove(key);
        return done.Count > 0;
    }

    /// <summary>True if all the shown rows are due: the bubble empties at once and goes back into its badge (otherwise a single row leaves).</summary>
    public bool EmptiesOnExpire(DateTimeOffset now) => _Alerts.Count > 0 && _Alerts.Values.All(a => a.Until is { } until && until <= now);

    /// <summary>"Hide": collapses, all the shown rows leave; they are not held against a new end.</summary>
    public bool Hide()
    {
        var any = _Alerts.Count > 0;
        _Alerts.Clear();
        return any;
    }

    /// <summary>"Ignore": the row leaves and this operation will show nothing again (neither arrival nor end).</summary>
    public void Ignore(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _Alerts.Remove(key);
        _Ignored.Add(key);
    }

    /// <summary>At most <paramref name="max" /> rows to show, and the number of those that "+ N" sums up.</summary>
    public static (IReadOnlyList<TrayAlert> Shown, int More) Visible(IReadOnlyList<TrayAlert> alerts, int max)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        var shown = alerts.Take(Math.Max(1, max)).ToList();
        return (shown, alerts.Count - shown.Count);
    }
}
