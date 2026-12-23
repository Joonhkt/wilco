using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Actions on a backup in a storage other than PBS (NAS, folder): protect, annotate, delete.
///     A PBS backup has its own actions (PBS › Content). Deletion is irreversible: VM name typed again, refused if protected. Pure core.
/// </summary>
public static class BackupVolumeRules
{
    /// <summary>Backup in a file storage (vzdump archive), not in a PBS: the row menu opens only for it.</summary>
    public static bool IsFileBackup(BackupDto backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return !RestoreOptionsRules.IsPbsVolume(backup.VolId) && backup.VolId.Contains(":backup/vzdump-", StringComparison.Ordinal);
    }

    /// <summary>Valid note (1,024 characters at most, no control character) and non-PBS backup; null if allowed.</summary>
    public static string? EditRefusal(BackupDto? backup, BackupVolumeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (backup is null || !IsFileBackup(backup))
            return Messages.BackupVolume_NotFile;
        return PbsValidator.Notes(request.Notes);
    }

    /// <summary>Refusal of a deletion: not found or PBS, protected (Proxmox would refuse it), VM name typed wrong; null if allowed.</summary>
    public static string? DeleteRefusal(BackupDto? backup, string? confirm, string guestName, int vmId)
    {
        if (backup is null || !IsFileBackup(backup))
            return Messages.BackupVolume_NotFile;
        if (backup.Protected)
            return Messages.BackupVolume_Protected;
        return ConfirmNameRules.MatchesGuest(confirm, guestName, vmId) ? null : string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_ConfirmName, guestName);
    }

    /// <summary>Form of the PUT …/content/{volid}: the note (empty removes it) and the protection as 0/1.</summary>
    public static Dictionary<string, string?> Form(BackupVolumeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Dictionary<string, string?>
        {
            ["notes"] = request.Notes.Trim(),
            ["protected"] = request.Protected ? "1" : "0"
        };
    }

    /// <summary>What will remain after the deletion: number of backups of the VM, and the date of the oldest one (null if none is left).</summary>
    public static (int Count, DateTimeOffset? Oldest) Remaining(IEnumerable<BackupDto> backups, string volId)
    {
        ArgumentNullException.ThrowIfNull(backups);
        var left = backups.Where(b => b.VolId != volId && !b.OfEarlierGuest).ToList();
        return (left.Count, left.Count == 0 ? null : left.Min(b => b.Created));
    }

    /// <summary>Audit detail: "protégée ; note « … »" or "non protégée ; sans note".</summary>
    public static string Detail(BackupVolumeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var notes = request.Notes.Trim();
        return $"volume={request.VolId}; {(request.Protected ? "protégée" : "non protégée")}; {(notes.Length == 0 ? "sans note" : $"note={notes}")}";
    }
}
