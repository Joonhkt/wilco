using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Confirmation of "Delete" (pure core, shared by the window and the API): the name of the VM for a single one, "supprimer 6 VM" for
///     several (typing "6" would be too short for a definitive action).
/// </summary>
/// <summary>What follows a forced stop attempt before deletion.</summary>
public enum StopDecision
{
    Done,
    Retry,
    GiveUp
}

public static class GuestDeleteRules
{
    /// <summary>
    ///     Running, paused: according to the status read again from Proxmox ("status/current") rather than the cached inventory, which may be
    ///     one reading behind (VM back from migration, running, seen as stopped). Unreadable status: the inventory.
    /// </summary>
    public static (bool Running, bool Paused) LiveState(string? status, string? qmpStatus, string cachedStatus)
    {
        if (string.IsNullOrEmpty(status))
            return (cachedStatus is GuestStatuses.Running or GuestStatuses.Paused, cachedStatus == GuestStatuses.Paused);
        var paused = status == GuestStatuses.Paused || (status == GuestStatuses.Running && qmpStatus == GuestStatuses.Paused);
        return (status == GuestStatuses.Running || paused, paused);
    }

    /// <summary>Exact text to type: the name of the VM, or "supprimer N VM".</summary>
    public static string ConfirmText(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 1 ? names[0] : string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_ConfirmMany, names.Count);
    }

    /// <summary>
    ///     Stops attempted before deleting a running VM, in order: the clean shutdown then, if it fails, the forced stop; with "Force stop right
    ///     away", the forced stop alone (never waiting for the OS).
    /// </summary>
    public static IReadOnlyList<PowerAction> StopAttempts(bool forceNow) => forceNow ? [PowerAction.Stop] : [PowerAction.Shutdown, PowerAction.Stop];

    /// <summary>Forced stop attempts before giving up the deletion: the setting, bounded from 1 to 10.</summary>
    public static int ForcedStopAttempts(long configured) => (int)Math.Clamp(configured, 1, 10);

    /// <summary>After forced stop attempt number <paramref name="attempt" />: done (VM stopped), another attempt, or giving up.</summary>
    public static StopDecision NextStop(int attempt, int maxAttempts, bool stopped) =>
        stopped ? StopDecision.Done : attempt < maxAttempts ? StopDecision.Retry : StopDecision.GiveUp;

    /// <summary>Final refusal: the VM did not stop, with Proxmox's reason from the last task if it is known.</summary>
    public static string StopFailedMessage(string name, string? reason) => string.IsNullOrWhiteSpace(reason) || reason.StartsWith("OK", StringComparison.Ordinal)
        ? string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_StopFailed, name)
        : string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_StopFailedWhy, name, reason.Trim());

    /// <summary>
    ///     Sentence of the "Stop then delete" box: "clean shutdown, then forced after 30 s"; with "Force stop right away", the risk in one
    ///     sentence (data not yet written is lost).
    /// </summary>
    public static string StopNote(bool forceNow, long gracefulSeconds) => forceNow
        ? Messages.GuestDelete_StopNote_Forced
        : string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_StopNote_Graceful, gracefulSeconds);

    /// <summary>Typed text matches: the name of a VM, or "supprimer N VM" (common rule <see cref="ConfirmNameRules" />).</summary>
    public static bool Confirmed(string? typed, IReadOnlyList<string> names) => ConfirmNameRules.Matches(typed, ConfirmText(names));

    /// <summary>
    ///     Scheduled backups that include the VM (enabled or not), stated in the window: the deleted VM will no longer be in them (Proxmox
    ///     removes it, purge); null if none.
    /// </summary>
    public static string? JobsWarning(GuestSummary guest, IReadOnlyList<BackupJobDto> jobs)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(jobs);
        // "All VMs (except …)": the job does not change, the VM is simply not there any more; nothing to say.
        var names = jobs.Where(j => j.Selection != BackupSelection.All && BackupCoverageRules.Covers(j with { Enabled = true }, guest))
            .Select(j => $"« {BackupPlannerRules.Name(j)} »").ToList();
        return names.Count == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Messages.GuestDelete_InBackupJob : Messages.GuestDelete_InBackupJobs, guest.Name,
                ObjectList.Block(names));
    }

    /// <summary>
    ///     Why the PBS backups of a VM cannot be deleted along with it, null otherwise: group mixed with that of another datacenter, unreadable
    ///     group, or unreadable storages of another datacenter (<paramref name="writerWarnings" />: it may write into this same group, the
    ///     collision cannot be seen; when in doubt, nothing is deleted).
    /// </summary>
    public static string? BackupsProblem(IReadOnlyList<GuestPbsGroupDto> groups, IReadOnlyList<string> writerWarnings)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(writerWarnings);
        if (groups.FirstOrDefault(g => g is { Exists: true, Collisions.Count: > 0 }) is { } mixed)
            return string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_BackupsMixed, mixed.Group, ObjectList.Block(mixed.Collisions));
        if (groups.FirstOrDefault(g => g is { Exists: true, SharedWith.Count: > 0 }) is { } shared)
            return string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_BackupsShared, shared.Group, ObjectList.Block(shared.SharedWith));
        if (groups.FirstOrDefault(g => g.Error is not null) is { } unreadable)
            return string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_BackupsUnreadable, unreadable.Storage, unreadable.Error);
        return groups.Any(g => g.Exists) && writerWarnings.Count > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.GuestDelete_BackupsUncertain, writerWarnings[0])
            : null;
    }

    /// <summary>
    ///     The backups that the window offers to delete along with the VMs (PBS one by one, non-PBS by their volume): one key per backup, sent
    ///     back as is on launch (<see cref="GuestDeleteRequest.SeenBackups" />).
    /// </summary>
    public static IReadOnlyList<string> BackupKeys(IEnumerable<GuestDeleteItemDto> guests) =>
    [
        .. guests.SelectMany(g => g.FileBackups.Select(b => $"{g.DatacenterId}|{g.VmId}|file|{b.VolId}")
            .Concat(g.Backups.SelectMany(b => b.Snapshots.Select(t =>
                $"{g.DatacenterId}|{g.VmId}|pbs|{b.ServerId}|{b.Datastore}|{b.Namespace}|{b.Group}|{t.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}"))))
    ];

    /// <summary>
    ///     Backups read again on launch that the window did not show (made meanwhile): the deletion is then refused, nothing is sent; a backup
    ///     that has disappeared since (purge) does not matter, only the ones seen are deleted.
    /// </summary>
    public static IReadOnlyList<string> UnseenBackups(IReadOnlyCollection<string> seen, IEnumerable<GuestDeleteItemDto> current)
    {
        var shown = seen.ToHashSet(StringComparer.Ordinal);
        return [.. BackupKeys(current).Where(k => !shown.Contains(k))];
    }
}
