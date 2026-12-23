using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Live output of a step (update of a node, packages of a VM, Windows Update): open by default when the step
///     runs, with only the last lines (a button shows everything), and the lines that apt rewrites ("(Reading database ... 5%",
///     carriage returns) counted as a single one.
/// </summary>
public static partial class StepOutputRules
{
    /// <summary>The person's choice on an output: remembered for the page, it overrides the default opening.</summary>
    public enum Choice
    {
        /// <summary>No choice: the default opening applies.</summary>
        None,
        Opened,
        Closed
    }

    [GeneratedRegex(@"^(?<head>.*?)\s*(?<n>\d{1,3})%\s*$")]
    private static partial Regex ProgressLine();

    /// <summary>
    ///     The output to display: for each line, a carriage return only keeps what follows the last one (apt rewrites the line);
    ///     consecutive lines with the same beginning and a different percentage ("(Reading database ... 5%" then "... 100%") make only one,
    ///     the last.
    /// </summary>
    public static IReadOnlyList<string> Fold(IReadOnlyList<string> lines)
    {
        var folded = new List<string>(lines.Count);
        string? previousHead = null;
        foreach (var raw in lines)
        {
            var line = raw;
            var cr = line.TrimEnd('\r').LastIndexOf('\r');
            if (cr >= 0)
                line = line[(cr + 1)..];
            line = line.TrimEnd('\r');
            var match = ProgressLine().Match(line);
            var head = match.Success && match.Groups["head"].Value.Length > 0 ? match.Groups["head"].Value : null;
            if (head is not null && head == previousHead && folded.Count > 0)
                folded[^1] = line;
            else
                folded.Add(line);
            previousHead = head;
        }

        return folded;
    }

    /// <summary>The last <paramref name="count" /> lines (after folding), the most recent at the bottom; all of them if <paramref name="all" />.</summary>
    public static IReadOnlyList<string> Visible(IReadOnlyList<string> lines, int count, bool all)
    {
        var folded = Fold(lines);
        return all || folded.Count <= count ? folded : folded.Skip(folded.Count - Math.Max(1, count)).ToList();
    }

    /// <summary>Lines hidden by the reduced view (the "Show all" button is only offered if there are any).</summary>
    public static int Hidden(IReadOnlyList<string> lines, int count) => Math.Max(0, Fold(lines).Count - Math.Max(1, count));

    /// <summary>
    ///     The step whose output opens by default: the one that is running (otherwise the one that is waiting) and has an output; if several are running
    ///     (cluster, VMs in parallel), the first only, the others stay collapsed. Null: none.
    /// </summary>
    public static int? AutoOpenIndex(IReadOnlyList<JobStepDto> steps)
    {
        var live = steps.Where(s => s.HasOutput && !s.Resumed).OrderBy(s => s.Index).ToList();
        var running = live.Find(s => s.State == JobState.Running);
        return (running ?? live.Find(s => s.State == JobState.Waiting))?.Index;
    }

    /// <summary>The output of <paramref name="step" /> is open: the person's choice first, otherwise the default opening.</summary>
    public static bool IsOpen(JobStepDto step, int? autoOpen, Choice choice) =>
        choice switch
        {
            Choice.Opened => true,
            Choice.Closed => false,
            _ => step.Index == autoOpen
        };

    /// <summary>
    ///     The output of the step needs to be read again: it is running, it is open without ever having been read, or it has just finished while the
    ///     last reading dates from a round where it was still running (<paramref name="readWhileRunning" />): its last lines are missing.
    /// </summary>
    public static bool NeedsRead(JobStepDto step, bool open, bool loaded, bool readWhileRunning) =>
        step.HasOutput && (step.State == JobState.Running || (open && !loaded) || (readWhileRunning && step.State is not (JobState.Pending or JobState.Waiting)));

    /// <summary>Number of lines of the reduced view, bounded to 5 to 30.</summary>
    public static int TailCount(long setting) => (int)Math.Clamp(setting, 5, 30);
}
