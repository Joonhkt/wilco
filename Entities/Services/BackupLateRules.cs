using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Why a late VM was not backed up: not in a job, job disabled, or active job whose scheduled time has not come yet.</summary>
public static class BackupLateRules
{
    /// <summary>
    ///     Cause in one sentence, read from the scheduled jobs of the datacenter: disabled job first (re-enabling it fixes everything), then
    ///     not in any job, then the schedule of the job that takes it.
    /// </summary>
    public static string Reason(GuestSummary guest, IReadOnlyList<BackupJobDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(jobs);
        var plan = BackupCoverageRules.ForGuest(guest, jobs);
        if (plan.Covering.Count > 0)
            return string.Format(CultureInfo.CurrentCulture, Messages.Sante_LateReason_Schedule, string.Join(", ", plan.Covering.Select(Label)));
        return plan.Disabled.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_LateReason_Disabled, string.Join(", ", plan.Disabled.Select(j => j.Id)))
            : Messages.Sante_LateReason_NoJob;
    }

    private static string Label(BackupJobDto job)
    {
        var when = BackupJobRules.Schedule(job.Schedule);
        return when.Length == 0 ? job.Id : $"{job.Id}, {when}";
    }
}
