using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Back up the host" step of the maintenance (a backup of the host before updating it, only when
///     relevant): pure core, tested. Relevant when there are packages to install, the host backup
///     is configured for this datacenter (PBS and maintenance key) and no recent copy exists; otherwise "not needed", the
///     reason in one line, never blocking. A failed copy asks the question "Retry" or "Continue without backup".
/// </summary>
public static class MaintenanceHostBackupRules
{
    /// <summary>Identifiers of the choices of the question asked when the copy fails.</summary>
    public const string Retry = "retry";

    public const string Continue = "continue";

    /// <summary>
    ///     Retained operations: "Back up the host" only with "Update" and the setting enabled; it is never added, only
    ///     removed (unticked by the person, it stays so).
    /// </summary>
    public static MaintenanceOperations Effective(MaintenanceOperations operations, bool enabled) =>
        enabled && operations.HasFlag(MaintenanceOperations.Update) ? operations : operations & ~MaintenanceOperations.BackupHost;

    /// <summary>The host backup map (PBS, copies) is to be read: except when we already know there is nothing to update.</summary>
    public static bool NeedsCard(int? packages) => packages != 0;

    /// <summary>
    ///     Verdict: nothing to update (packages read, none); host backup not configured (<paramref name="problem" />); copy more recent
    ///     than <paramref name="fresh" />; otherwise the copy is made. Unreadable packages: we back up anyway.
    /// </summary>
    /// <param name="packages">Packages to install, null if they are unreadable.</param>
    /// <param name="problem">What prevents backing up (no PBS, no key, node not reached), null: ready.</param>
    /// <param name="pbsName">Target PBS server.</param>
    /// <param name="lastCopy">Last copy of the host in the PBS, null if there is none (or unreadable).</param>
    /// <param name="now">Now.</param>
    /// <param name="fresh">Age under which a copy is enough.</param>
    /// <param name="zone">Display time zone.</param>
    public static MaintenanceHostBackupDto Verdict(int? packages, string? problem, string? pbsName, DateTimeOffset? lastCopy, DateTimeOffset now, TimeSpan fresh,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (packages == 0)
            return new MaintenanceHostBackupDto { Reason = Messages.MaintenanceHostBackup_NothingToUpdate };
        // Without PBS: not configured; PBS found but node unreachable with the key: impossible, with its reason (skipped likewise).
        if (problem is not null)
            return string.IsNullOrWhiteSpace(pbsName)
                ? new MaintenanceHostBackupDto { Reason = Messages.MaintenanceHostBackup_NotSet }
                : new MaintenanceHostBackupDto { Impossible = true, Reason = problem.Trim() };
        if (lastCopy is { } copy && copy <= now && now - copy < fresh)
            return new MaintenanceHostBackupDto
            {
                Reason = string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Fresh, HostBackupRules.CopyDay(copy, now, zone),
                    TimeZoneInfo.ConvertTime(copy, zone).ToString("HH:mm", CultureInfo.InvariantCulture))
            };
        return new MaintenanceHostBackupDto
        {
            Needed = true,
            Reason = string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_ToPbs, string.IsNullOrWhiteSpace(pbsName) ? "PBS" : pbsName.Trim())
        };
    }

    /// <summary>Line of the plan and of the step: what will be done, "Not needed: reason", or "Skipped, … impossible: reason".</summary>
    public static string Line(MaintenanceHostBackupDto verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return verdict.Needed ? verdict.Reason
            : string.Format(CultureInfo.CurrentCulture, verdict.Impossible ? Messages.MaintenanceHostBackup_Impossible : Messages.MaintenanceHostBackup_NotNeeded, verdict.Reason);
    }

    /// <summary>Question asked when the copy fails: never a silent skip, never a silent block.</summary>
    public static string Instruction(string node, string? reason) =>
        string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Ask, node, string.IsNullOrWhiteSpace(reason) ? "?" : reason.Trim());

    /// <summary>"Retry", "Continue without backup".</summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices() =>
    [
        new(Retry, Messages.MaintenanceHostBackup_Retry, "bi-arrow-clockwise"),
        new(Continue, Messages.MaintenanceHostBackup_Continue, "bi-exclamation-triangle", Danger: true)
    ];
}
