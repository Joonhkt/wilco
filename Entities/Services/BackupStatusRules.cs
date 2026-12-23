using Entities.Models;

namespace Entities.Services;

/// <summary>State of a VM's last backup, for the Backup column of a datacenter page.</summary>
public enum BackupState
{
    /// <summary>Recent backup.</summary>
    Ok,

    /// <summary>Older than the warning threshold (orange).</summary>
    Old,

    /// <summary>Older than the alert threshold (red).</summary>
    VeryOld,

    /// <summary>The VM's last vzdump failed after its last successful backup (red).</summary>
    Failed,

    /// <summary>No backup found although the VM should have one (red).</summary>
    Missing,

    /// <summary>No backup, and none expected (stopped VM, template, Lab, "nobackup" tag).</summary>
    NotExpected,

    /// <summary>Sauvegardes non lues.</summary>
    Unknown
}

/// <summary>Verification of a backup on the VM page, as given by the PBS.</summary>
public enum BackupVerification
{
    /// <summary>vzdump file (not on a PBS): nothing to say.</summary>
    None,

    /// <summary>PBS backup not verified (yet).</summary>
    Unverified,

    /// <summary>Last PBS verification successful.</summary>
    Ok,

    /// <summary>Last PBS verification failed.</summary>
    Failed
}

/// <summary>Last backups of a datacenter's VMs (pure core, tested): matching on the API side, state displayed on the interface side.</summary>
public static class BackupStatusRules
{
    /// <summary>
    ///     Verification of a row on the VM page: only "ok" counts as verified, "failed" as failed; a PBS backup
    ///     ("pbs-vm", "pbs-ct" format) without a successful state is never said to be verified; a vzdump file has no verification.
    /// </summary>
    public static BackupVerification Verification(BackupDto backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return backup.Verification switch
        {
            "ok" => BackupVerification.Ok,
            "failed" => BackupVerification.Failed,
            _ => backup.Format.StartsWith("pbs-", StringComparison.Ordinal) || backup.Verification is { Length: > 0 }
                ? BackupVerification.Unverified
                : BackupVerification.None
        };
    }

    /// <summary>
    ///     One row per VM of <paramref name="vmIds" /> (in that order, no duplicates): its last backup (<paramref name="backups" />,
    ///     by VMID) and its last vzdump failure (the most recent of <paramref name="failures" />, already limited to the datacenter).
    /// </summary>
    public static IReadOnlyList<GuestBackupStatusDto> Merge(IEnumerable<int> vmIds, IReadOnlyDictionary<int, ClientBackupDto> backups,
        IEnumerable<PbsBackupFailureDto> failures)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(failures);
        var lastFailures = failures.GroupBy(f => f.VmId).ToDictionary(g => g.Key, g => g.MaxBy(f => f.Time)!);
        return vmIds.Distinct().Select(vmId =>
        {
            var backup = backups.GetValueOrDefault(vmId);
            var failure = lastFailures.GetValueOrDefault(vmId);
            return new GuestBackupStatusDto
            {
                VmId = vmId, LastBackup = backup?.At, Storage = backup?.Storage, SizeBytes = backup?.SizeBytes, LastFailure = failure?.Time,
                FailureMessage = failure?.Message
            };
        }).ToList();
    }

    /// <summary>
    ///     Displayed state: a failure more recent than the last backup wins; without a backup, missing if the VM should have one
    ///     (<paramref name="expected" />, see <see cref="BackupPolicy.Expected" />); otherwise according to its age (the backups' "Age of a last
    ///     backup" settings, in hours). Backups not read: unknown.
    /// </summary>
    public static BackupState State(GuestBackupStatusDto? status, bool expected, DateTimeOffset now, long warningHours, long alertHours)
    {
        if (status is null)
            return BackupState.Unknown;
        if (status.LastFailure is { } failed && (status.LastBackup is not { } done || failed > done))
            return BackupState.Failed;
        if (status.LastBackup is not { } last)
            return expected ? BackupState.Missing : BackupState.NotExpected;
        return PbsContentRules.AgeLevel(last, now, warningHours, alertHours) switch
        {
            "danger" => BackupState.VeryOld,
            "warning" => BackupState.Old,
            _ => BackupState.Ok
        };
    }
}
