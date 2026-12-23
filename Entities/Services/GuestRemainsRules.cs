using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the page of a deleted VM: what is left of it (backups grouped by storage, scheduled backups that mention it, HA
///     resource) and its life as a timeline (creation, migrations, last backup, deletion), from the journal.
/// </summary>
public static partial class GuestRemainsRules
{
    /// <summary>
    ///     A datacenter is read again on a tab change (<paramref name="onlyMissing" />) as long as its kept list is missing or empty: an empty
    ///     list may be that of a failed reading (the server then answers "none"), retrying it only costs one reading.
    /// </summary>
    public static bool MustReadDeleted(bool onlyMissing, IReadOnlyCollection<DeletedGuestDto>? kept) => !onlyMissing || kept is null || kept.Count == 0;

    /// <summary>Migrations kept on the timeline (the most recent ones): it stays short.</summary>
    public const int MigrationsShown = 2;

    /// <summary>
    ///     Life of a deleted VM ("Its life" timeline) from the journal, from most recent to oldest (<paramref name="rows" />): its last
    ///     deletion, its migrations, back to its birth (New VM, clone or restore to this number, <see cref="GuestCreatorRules.CreatedVmId" />)
    ///     or the previous deletion; never the life of an earlier VM with the same number. No deletion: empty.
    /// </summary>
    public static IReadOnlyList<GuestLifeEventDto> Life(IEnumerable<GuestCreationRow> rows, int vmId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var events = new List<GuestLifeEventDto>();
        foreach (var row in rows)
        {
            var own = row.EntityId == id;
            if (own && row.Action == AuditActions.Destroy)
            {
                if (events.Count > 0)
                    break;
                events.Add(new GuestLifeEventDto(GuestLifeKind.Deleted, row.At));
                continue;
            }

            if (events.Count == 0)
                continue;
            if (GuestCreatorRules.CreatedVmId(row) == vmId)
            {
                events.Add(new GuestLifeEventDto(GuestLifeKind.Created, row.At));
                break;
            }

            if (own && row.Action == AuditActions.Migrate)
                events.Add(new GuestLifeEventDto(GuestLifeKind.Migrated, row.At, MigrationTarget(row.Details)));
        }

        return events;
    }

    /// <summary>Arrival node of a migration, read from the detail of its journal entry ("pve1 → pve2; online=…"); null otherwise.</summary>
    public static string? MigrationTarget(string? details)
    {
        var match = MigrationRegex().Match(details ?? "");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Pool of the VM, read from the detail of its deletion ("compta2 (104); disques purgés; pool=CRY"); null otherwise.</summary>
    public static string? PoolOf(string? details)
    {
        var match = PoolRegex().Match(details ?? "");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>VM or container from the volume of a backup ("pbs:backup/vm/104/…", "nas:backup/vzdump-lxc-104-…"); null otherwise.</summary>
    public static GuestType? TypeOf(string? volId)
    {
        var volume = volId ?? "";
        if (volume.Contains(":backup/vm/", StringComparison.Ordinal) || volume.Contains("vzdump-qemu-", StringComparison.Ordinal))
            return GuestType.Qemu;
        if (volume.Contains(":backup/ct/", StringComparison.Ordinal) || volume.Contains("vzdump-lxc-", StringComparison.Ordinal))
            return GuestType.Lxc;
        return null;
    }

    /// <summary>
    ///     VM number from the volume of a backup ("pbs:backup/vm/104/…", "…backup/ct/104/…", "nas:backup/vzdump-qemu-104-…",
    ///     "…vzdump-lxc-104-…"); null if the name carries none.
    /// </summary>
    public static int? VmIdOf(string? volId)
    {
        var match = VmIdRegex().Match(volId ?? "");
        return match.Success && int.TryParse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var vmId)
            ? vmId
            : null;
    }

    /// <summary>PBS snapshot of a volume "pbs:backup/vm/104/2026-10-17T20:00:00Z" (type, number, time); null for another volume.</summary>
    public static (string BackupType, string BackupId, DateTimeOffset Time)? PbsSnapshot(string? volId)
    {
        var match = PbsVolumeRegex().Match(volId ?? "");
        if (!match.Success || !DateTimeOffset.TryParse(match.Groups[3].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            return null;
        return (match.Groups[1].Value, match.Groups[2].Value, time);
    }

    /// <summary>Backups of the VM grouped by storage: count, first, last (size, volume), the most recent first.</summary>
    public static IReadOnlyList<GuestRemainsBackupsDto> Groups(IEnumerable<BackupCopyDto> copies, int vmId)
    {
        ArgumentNullException.ThrowIfNull(copies);
        return
        [
            .. copies.Where(c => c.VmId == vmId).GroupBy(c => c.Storage, StringComparer.Ordinal).Select(g =>
            {
                var last = g.MaxBy(c => c.At)!;
                return new GuestRemainsBackupsDto
                {
                    Storage = g.Key, Count = g.Count(), First = g.Min(c => c.At), Last = last.At, LastSize = last.Size, LastVolId = last.VolId ?? ""
                };
            }).OrderByDescending(g => g.Last)
        ];
    }

    /// <summary>
    ///     Last backup restorable from here, to a new VM: that of a declared PBS first (the most recent), otherwise that of a file storage
    ///     (vzdump archive of a folder, of a NAS); null if none is readable.
    /// </summary>
    public static GuestRemainsBackupsDto? LatestRestorable(IEnumerable<GuestRemainsBackupsDto>? groups)
    {
        var list = groups?.ToList() ?? [];
        return list.Where(b => b is { ServerId: not null, Writer: not null } && PbsSnapshot(b.LastVolId) is not null).MaxBy(b => b.Last)
               ?? list.Where(b => PbsRestoreRules.FileArchive(b.Storage, b.LastVolId) is not null).MaxBy(b => b.Last);
    }

    /// <summary>
    ///     Deleted VMs of which a backup remains: backed-up VMID absent from the inventory read (a VM that reused the VMID, a template: not
    ///     deleted), host backup ignored; their backups grouped by storage, the most recent first. Not deleted either: those moved elsewhere
    ///     (<paramref name="movedAway" />) and those alive in another datacenter that writes to the same storage
    ///     (<paramref name="others" />, same logic as the PBS page); the backups of a storage unreadable on a neighbor
    ///     (<paramref name="unreadStorages" />) do not count. Name: the first line of the notes of the last backup that has one (the journal of
    ///     its deletion takes precedence, read by the caller); null: unknown.
    /// </summary>
    public static IReadOnlyList<(int VmId, string? Name, IReadOnlyList<GuestRemainsBackupsDto> Groups)> Deleted(IEnumerable<BackupCopyDto> copies,
        IEnumerable<int> existing, IEnumerable<int>? movedAway = null, IEnumerable<OtherDatacenterGuests>? others = null,
        IEnumerable<string>? unreadStorages = null)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(existing);
        var blind = (unreadStorages ?? []).ToHashSet(StringComparer.Ordinal);
        var list = copies.Where(c => !blind.Contains(c.Storage)).ToList();
        var known = existing.Concat(movedAway ?? []).ToHashSet();
        var volumes = list.Select(c => c.VolId).Where(v => !string.IsNullOrEmpty(v)).ToHashSet(StringComparer.Ordinal);
        foreach (var other in others ?? [])
        {
            if (other.SameBackupStorage || other.Copies.Any(c => c.VolId is { Length: > 0 } volume && volumes.Contains(volume)))
                known.UnionWith(other.VmIds);
        }

        return
        [
            .. list.Where(c => c.VmId > 0 && !known.Contains(c.VmId) && !(c.VolId ?? "").Contains(":backup/host/", StringComparison.Ordinal))
                .GroupBy(c => c.VmId).OrderBy(g => g.Key)
                .Select(g => (g.Key, NameFromNotes(g), Groups(g, g.Key)))
        ];
    }

    private static string? NameFromNotes(IEnumerable<BackupCopyDto> copies) =>
        copies.Where(c => !string.IsNullOrWhiteSpace(c.Notes)).MaxBy(c => c.At)?.Notes!.Split('\n')[0].Trim() is { Length: > 0 } name ? name : null;

    /// <summary>The scheduled backup mentions the VM in its list ("these VMs").</summary>
    public static bool Cites(BackupJobDto job, int vmId)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Selection == BackupSelection.VmIds && job.VmIds.Contains(vmId);
    }

    /// <summary>The backup as is, without this VM in its list ("Clean up" of a deleted VM).</summary>
    public static BackupJobRequest WithoutGuest(BackupJobDto job, int vmId)
    {
        ArgumentNullException.ThrowIfNull(job);
        return BackupCoverageRules.WithGuests(job, []) with { VmIds = [.. job.VmIds.Where(id => id != vmId)] };
    }

    /// <summary>
    ///     The timeline: creation (if the journal knows it), the last <see cref="MigrationsShown" /> migrations, the last backup, the
    ///     deletion; in time order.
    /// </summary>
    public static IReadOnlyList<GuestLifeEventDto> Timeline(IEnumerable<GuestLifeEventDto> journal, DateTimeOffset? lastBackup)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var events = journal.ToList();
        var steps = new List<GuestLifeEventDto>();
        var created = events.Where(e => e.Kind == GuestLifeKind.Created).MinBy(e => e.At);
        if (created is not null)
            steps.Add(created);
        steps.AddRange(events.Where(e => e.Kind == GuestLifeKind.Migrated).OrderByDescending(e => e.At).Take(MigrationsShown));
        // A backup from before its birth is that of an earlier VM with the same number: not on its timeline.
        if (lastBackup is { } backup && (created is null || backup >= created.At))
            steps.Add(new GuestLifeEventDto(GuestLifeKind.LastBackup, backup));
        if (events.Where(e => e.Kind == GuestLifeKind.Deleted).MaxBy(e => e.At) is { } deleted)
            steps.Add(deleted);
        return [.. steps.OrderBy(e => e.At).ThenBy(e => e.Kind)];
    }

    [GeneratedRegex(@"→\s*([^;\s]+)")]
    private static partial Regex MigrationRegex();

    [GeneratedRegex(@"(?:^|;)\s*pool=([^;\s]+)")]
    private static partial Regex PoolRegex();

    [GeneratedRegex(@":backup/(?:vm|ct)/(\d+)(?:/|$)|vzdump-(?:qemu|lxc)-(\d+)-")]
    private static partial Regex VmIdRegex();

    [GeneratedRegex(@":backup/(vm|ct)/(\d+)/([0-9T:\-]+Z)$")]
    private static partial Regex PbsVolumeRegex();
}
