using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What a finished maintenance left in place: the instruction and the command to undo it by hand (null: no command).</summary>
public sealed record MaintenanceLeftover(string Instruction, string? Command);

/// <summary>
///     Cleanup after a maintenance interrupted, stopped on failure or finished with the node stopped (pure core): "Prepare" set noout or
///     "Put in maintenance" put the node into HA maintenance, and "Check" or "Leave maintenance" did not
///     remove them (job interrupted, remainder suspended then abandoned, "Stop"); "Stop" shut down the node, to be powered back on. Read from the steps
///     of the job: noout set by this maintenance (not "already set"), HA maintenance confirmed ("Done") or observed by
///     the application, their removal succeeded or not, node shutdown succeeded.
/// </summary>
public static class MaintenanceCleanup
{
    private const string HaEnable = "ha-manager crm-command node-maintenance enable ";
    private const string HaDisable = "ha-manager crm-command node-maintenance disable ";

    /// <summary>Cleanup command for noout.</summary>
    public const string NooutUnset = "ceph osd unset noout";

    /// <param name="job">Maintenance.</param>
    /// <param name="nooutGone">noout read on the cluster, no longer set: someone removed it since.</param>
    public static IReadOnlyList<MaintenanceLeftover> Pending(JobDto job, bool nooutGone = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.Maintenance || !job.IsFinished)
            return [];

        var leftovers = new List<MaintenanceLeftover>();
        if (!nooutGone && LeftNoout(job))
            leftovers.Add(new MaintenanceLeftover(Messages.Maintenance_Cleanup_Noout, NooutUnset));

        var disabled = Confirmed(job, HaDisable).ToHashSet(StringComparer.Ordinal);
        foreach (var node in Confirmed(job, HaEnable).Where(n => !disabled.Contains(n) && !NotInMaintenance(job, n)))
            leftovers.Add(new MaintenanceLeftover(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Cleanup_Ha, node), HaDisable + node));

        if (LeftBackups(job))
            leftovers.Add(new MaintenanceLeftover(Messages.Maintenance_Cleanup_Backups, null));

        if (MaintenancePlanner.WizardNode(job.Origin) is { } off && ShutDown(job, off))
            leftovers.Add(new MaintenanceLeftover(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Cleanup_PowerOn, off), null));
        return leftovers;
    }

    /// <summary>
    ///     noout set by this maintenance (its result, or the confirmed fallback manual action) and not removed since: to be removed. A maintenance of
    ///     the whole cluster sets and removes it once per server: its last step about it decides.
    /// </summary>
    public static bool LeftNoout(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.Maintenance || !job.IsFinished)
            return false;
        int Last(Func<string> label, Func<string> message) =>
            job.Steps.Where(s => LanguageScope.InAnyLanguage(() => Done(s, label(), message()))).Select(s => s.Index).DefaultIfEmpty(-1).Max();
        return Last(() => Messages.Maintenance_Step_NooutSet, () => Messages.Maintenance_NooutSet)
               > Last(() => Messages.Maintenance_Step_NooutUnset, () => Messages.Maintenance_NooutUnset);
    }

    /// <summary>Scheduled backups paused by this maintenance, no step after the pause turned them back on.</summary>
    private static bool LeftBackups(JobDto job)
    {
        int Last(Func<JobStepDto, bool> matches) =>
            job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning && LanguageScope.InAnyLanguage(() => matches(s))).Select(s => s.Index).DefaultIfEmpty(-1).Max();
        return Last(s => s.Label == Messages.Maintenance_Step_BackupsPause && s.Message?.StartsWith(Before(Messages.Maintenance_BackupsPaused), StringComparison.Ordinal) == true)
               > Last(s => s.Label == Messages.Maintenance_Step_BackupsResume);
    }

    /// <summary>Start of a text, up to its first value.</summary>
    private static string Before(string format) => format[..format.IndexOf("{0}", StringComparison.Ordinal)];

    /// <summary>Maintenance of this node, or of the whole cluster (started from its wizard or from the page of the datacenter).</summary>
    public static bool Covers(JobDto job, string node)
    {
        ArgumentNullException.ThrowIfNull(job);
        return MaintenancePlanner.WizardNode(job.Origin) is { } origin
            ? origin == MaintenancePlanner.ClusterChoice || origin == node
            : job.Origin == AppLinks.Datacenter(job.DatacenterId);
    }

    /// <summary>
    ///     This maintenance really set or removed noout ("set" or "remove" step succeeded with its result, removal from a previous maintenance,
    ///     or manual action done): the earlier one has nothing left behind. A step merely planned, interrupted, failed, "already set", "left
    ///     as is" or informational (Ceph absent or excluded) does not count: the noout of a previous maintenance stays set.
    /// </summary>
    public static bool HandledNoout(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.Any(s => LanguageScope.InAnyLanguage(() =>
        {
            return Done(s, Messages.Maintenance_Step_NooutSet, Messages.Maintenance_NooutSet)
                   || Done(s, Messages.Maintenance_Step_NooutUnset, Messages.Maintenance_NooutUnset)
                   || (s.Label == Messages.Maintenance_Step_NooutUnset && s.State is JobState.Ok or JobState.Warning
                       && s.Message?.StartsWith(Before(Messages.Maintenance_NooutLeftoverUnset), StringComparison.Ordinal) == true);
        }));
    }

    /// <summary>
    ///     Step that succeeded by doing the thing (its result), or fallback manual action confirmed or observed. Label and result compared in the
    ///     current language: the caller goes through <see cref="LanguageScope.InAnyLanguage" />.
    /// </summary>
    internal static bool Done(JobStepDto step, string label, string message) =>
        step.Label == label && step.State is JobState.Ok or JobState.Warning
                            && (step.Message == message || step.Manual?.Resolution is JobManualResolution.Done or JobManualResolution.Detected);

    /// <summary>Nodes of the manual actions confirmed ("Done") or observed by the application whose command starts this way.</summary>
    private static IEnumerable<string> Confirmed(JobDto job, string prefix) =>
        job.Steps.Where(s => s.Manual is { Resolution: JobManualResolution.Done or JobManualResolution.Detected, Command: { } command }
                             && command.StartsWith(prefix, StringComparison.Ordinal))
            .Select(s => s.Manual!.Command![prefix.Length..].Trim())
            .Distinct(StringComparer.Ordinal);

    /// <summary>"Leave maintenance" found that the node was not (or no longer) in it: its information step succeeded.</summary>
    private static bool NotInMaintenance(JobDto job, string node) =>
        job.Steps.Any(s => s is { Manual: null, State: JobState.Ok }
                           && LanguageScope.InAnyLanguage(() => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_HaDisable, node)));

    /// <summary>"Stop" shut down the node (its shutdown step succeeded) and the job did not see it come back ("Power back on" not succeeded).</summary>
    private static bool ShutDown(JobDto job, string node) =>
        job.Steps.Any(s => s.State is JobState.Ok or JobState.Warning
                           && LanguageScope.InAnyLanguage(() => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_NodeShutdown, node)))
        && !job.Steps.Any(s => s.State is JobState.Ok or JobState.Warning
                               && LanguageScope.InAnyLanguage(() => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_PowerOn, node)));
}
