using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Panel of the inventory bulk bar opened by a prepared link.</summary>
public enum InventoryPresetPanel
{
    Backup,
    Ha
}

/// <summary>
///     Resolved prepared link: panel to open, chosen HA action, VMs to check (null: none, the user checks them; the view is then limited
///     to these), HA filter to set (true: under HA, false: outside HA) and banner that says what was prepared.
/// </summary>
public sealed record InventoryPreset(InventoryPresetPanel Panel, BulkHaAction? HaAction, IReadOnlyList<int>? VmIds, bool? UnderHa, string Banner);

/// <summary>
///     Prepared links of the inventory (pure core, tested): <c>/inventory?dc={id}&amp;preset={nom}</c>, opened by the buttons of a
///     datacenter page. Selection and panel of the bulk bar ready; nothing is run without the user.
/// </summary>
public static class InventoryPresetRules
{
    /// <summary>"Back up" panel, nothing checked.</summary>
    public const string Backup = "backup";

    /// <summary>VMs whose last night backup failed, "Back up" panel.</summary>
    public const string BackupFailed = "backup-failed";

    /// <summary>VMs without a successful backup for N days (rule of the Health check), "Back up" panel.</summary>
    public const string BackupMissing = "backup-missing";

    /// <summary>HA panel on "Put under HA", view limited to the VMs outside HA.</summary>
    public const string HaAdd = "ha-add";

    /// <summary>HA panel on "Remove from HA", view limited to the VMs under HA.</summary>
    public const string HaRemove = "ha-remove";

    /// <summary>The link needs the backups of the datacenter (read by the caller).</summary>
    public static bool NeedsBackups(string? preset) => preset is BackupFailed or BackupMissing;

    /// <summary>
    ///     Resolves a prepared link; null for an unknown name.
    /// </summary>
    /// <param name="preset">Name of the link ("preset" parameter).</param>
    /// <param name="guests">VMs and containers of the link's datacenter.</param>
    /// <param name="backups">Backups of the datacenter (links that need them), null or in error: nothing is checked.</param>
    /// <param name="now">Now.</param>
    /// <param name="nightHours">Period of the "night": a more recent failure counts (parameter of a datacenter page).</param>
    /// <param name="maxAgeDays">Maximum age of the last backup (parameter of the "VMs without backup" Health check).</param>
    public static InventoryPreset? Resolve(string? preset, IReadOnlyList<GuestSummary> guests, DatacenterBackupsDto? backups, DateTimeOffset now,
        int nightHours, int maxAgeDays)
    {
        ArgumentNullException.ThrowIfNull(guests);
        switch (preset)
        {
            case Backup:
                return new InventoryPreset(InventoryPresetPanel.Backup, null, null, null, Messages.Ui_Preset_Backup);
            case HaAdd:
                return new InventoryPreset(InventoryPresetPanel.Ha, BulkHaAction.Add, null, false, Messages.Ui_Preset_HaAdd);
            case HaRemove:
                return new InventoryPreset(InventoryPresetPanel.Ha, BulkHaAction.Remove, null, true, Messages.Ui_Preset_HaRemove);
            case BackupFailed or BackupMissing when backups is null || backups.Error is not null:
                return new InventoryPreset(InventoryPresetPanel.Backup, null, null, null,
                    string.Format(CultureInfo.CurrentCulture, Messages.Ui_Preset_BackupsUnreadable, backups?.Error ?? "?"));
            case BackupFailed:
            {
                var ids = Failed(guests, backups!, now, nightHours);
                return new InventoryPreset(InventoryPresetPanel.Backup, null, ids, null, ids.Count == 0
                    ? Messages.Ui_Preset_BackupFailedNone
                    : string.Format(CultureInfo.CurrentCulture, Messages.Ui_Preset_BackupFailed, ids.Count));
            }
            case BackupMissing:
            {
                var ids = Missing(guests, backups!, now, maxAgeDays);
                return new InventoryPreset(InventoryPresetPanel.Backup, null, ids, null, string.Format(CultureInfo.CurrentCulture,
                    ids.Count == 0 ? Messages.Ui_Preset_BackupMissingNone : Messages.Ui_Preset_BackupMissing, ids.Count, maxAgeDays));
            }
            default:
                return null;
        }
    }

    /// <summary>
    ///     VMs (excluding templates) whose last vzdump failed after their last successful backup ("Failed" state of the Backup
    ///     column), this failure being less than <paramref name="nightHours" /> hours old; by number.
    /// </summary>
    public static IReadOnlyList<int> Failed(IReadOnlyList<GuestSummary> guests, DatacenterBackupsDto backups, DateTimeOffset now, int nightHours)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(backups);
        var since = now.AddHours(-Math.Max(1, nightHours));
        var statuses = backups.Guests.ToDictionary(s => s.VmId);
        return
        [
            .. guests.Where(g => !g.IsTemplate)
                .Where(g => statuses.GetValueOrDefault(g.VmId) is { LastFailure: { } failed } status && failed >= since
                            && BackupStatusRules.State(status, BackupPolicy.Expected(g), now, 0, 0) == BackupState.Failed)
                .Select(g => g.VmId).Distinct().Order()
        ];
    }

    /// <summary>
    ///     VMs without a successful backup for <paramref name="maxAgeDays" /> days, same rule as the "VMs without backup" Health check
    ///     (<see cref="BackupPolicy.Classify" />: running, excluding templates, lab, "nobackup" tag and VMs of the PBS); by number.
    /// </summary>
    public static IReadOnlyList<int> Missing(IReadOnlyList<GuestSummary> guests, DatacenterBackupsDto backups, DateTimeOffset now, int maxAgeDays)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(backups);
        var days = Math.Max(1, maxAgeDays);
        var latest = backups.Guests.Where(s => s.LastBackup is not null)
            .GroupBy(s => s.VmId)
            .ToDictionary(g => g.Key, g => g.Max(s => s.LastBackup!.Value.ToUnixTimeSeconds()));
        // "Behind" is of no use here: threshold equal to the maximum age, the list stays empty.
        return [.. BackupPolicy.Classify(guests, latest, now, days * 24.0, days, backups.PbsNames, backups.SkippedPrefixes).Missing.Select(g => g.VmId).Distinct()];
    }
}
