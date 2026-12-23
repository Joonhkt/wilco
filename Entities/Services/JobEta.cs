using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Estimate of the end of an operation from the elapsed time and its progress (pure core, tested).</summary>
public static class JobEta
{
    /// <summary>Avancement sous lequel on n'affiche rien : l'estimation serait n'importe quoi.</summary>
    public const double MinFraction = 0.05;

    /// <summary>Elapsed time under which nothing is displayed.</summary>
    public static readonly TimeSpan MinElapsed = TimeSpan.FromMinutes(1);

    /// <summary>Beyond it, the end time is given; below it, the remaining time.</summary>
    public static readonly TimeSpan RemainingLimit = TimeSpan.FromHours(1);

    /// <summary>
    ///     Remaining time (rule of three: elapsed × remaining / done); null if the operation is finished, progress &lt; 5%, less than a minute
    ///     elapsed or full progress. Never negative nor zero: the end time is never past.
    /// </summary>
    public static TimeSpan? Remaining(DateTimeOffset startedAt, DateTimeOffset now, double fraction, bool finished)
    {
        if (finished || fraction < MinFraction || fraction >= 1)
            return null;
        var elapsed = now - startedAt;
        if (elapsed < MinElapsed)
            return null;
        var remaining = elapsed * ((1 - fraction) / fraction);
        return remaining < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : remaining;
    }

    /// <summary>
    ///     Remaining time of the operation, from its overall progress (<see cref="JobProgress.Overall" />). A waiting
    ///     step of known duration (expected duration, guard with its delay) counts for at least what it has left; a step that waits for a
    ///     person (go-ahead, "Done") makes the end unknown: nothing rather than "~1 min left".
    /// </summary>
    public static TimeSpan? Remaining(JobDto job, DateTimeOffset now, double fraction)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.IsFinished)
            return null;
        if (job.Steps.Any(s => s is { Manual.Resolution: null, State: JobState.Running or JobState.Waiting }))
            return null;
        var extrapolated = Remaining(job.StartedAt, now, fraction, false);
        var wait = WaitLeft(job, now);
        if (wait is not { } left)
            return extrapolated;
        return extrapolated is { } guess && guess > left ? guess : left;
    }

    /// <summary>What is left of the running steps whose duration is known (the longest); null if there is none.</summary>
    public static TimeSpan? WaitLeft(JobDto job, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        TimeSpan? longest = null;
        foreach (var step in job.Steps.Where(s => s.State is JobState.Running or JobState.Waiting))
        {
            DateTimeOffset? end = step.Watch is { } watch ? watch.Deadline
                : step is { ExpectedSeconds: { } seconds, StartedAt: { } started } ? started.AddSeconds(seconds) : null;
            if (end is not { } until)
                continue;
            // Delay exceeded: the step does not end in the past, half a minute at least.
            var left = until - now < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : until - now;
            if (longest is null || left > longest)
                longest = left;
        }

        return longest;
    }

    /// <summary>Rise of the estimated end time under which the display keeps the previous one (avoids a "~1, ~2, ~1 min" that oscillates).</summary>
    public static readonly TimeSpan RaiseThreshold = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     Smoothed estimate: the end time already shown (<paramref name="shownEnd" />) is only pushed back by a minute or more; a smaller
    ///     rise keeps the old time (the remaining time goes down with the clock, half a minute at least). A drop always goes through.
    ///     Returns the remaining time to show and the end time to keep for the next call.
    /// </summary>
    public static (TimeSpan Remaining, DateTimeOffset End) Steady(DateTimeOffset? shownEnd, DateTimeOffset now, TimeSpan remaining)
    {
        var end = now + remaining;
        if (shownEnd is { } shown && shown > now && end > shown && end - shown < RaiseThreshold)
        {
            var kept = shown - now;
            return (kept < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : kept, shown);
        }

        return (remaining, end);
    }

    /// <summary>Displayed minutes, rounded up ("~12 min left"), one at least.</summary>
    public static int Minutes(TimeSpan remaining) => Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));

    /// <summary>"~12 min left" up to one hour remaining, then "ends around 17:40" (local time); never a past time.</summary>
    public static string Text(TimeSpan remaining, DateTimeOffset now)
    {
        if (remaining <= RemainingLimit)
            return T("encore ~{0} min", Minutes(remaining));
        var end = (now + remaining).ToLocalTime();
        // "17 h 40" is the French form; English reads the time like the rest of the screen ("17:40").
        return T("fin vers {0}", Entities.Localization.Text.IsEnglish ? DisplayFormat.Time(end) : string.Create(CultureInfo.InvariantCulture, $"{end.Hour} h {end.Minute:00}"));
    }
}
