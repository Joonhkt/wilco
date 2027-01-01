using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Whose a backup of a VM number is: the current VM's, that of an earlier VM with the same number, or of unknown origin.</summary>
public enum BackupOwnership
{
    Own,
    Earlier,
    Unknown
}

/// <summary>
///     Creation date of the VM carrying a number (pure core): the most recent of the reliable traces, because each one may be missing or
///     lie. "meta: ctime" of a clone is that of the template (copied by Proxmox), an old VM or a container has none; the wilco journal (New
///     VM, clone to this number, restore as a new VM, deletion of the number) and the Proxmox tasks of the number (creation, successful
///     deletion) say when this number started its current life. An in-place restore is not a birth (same VM).
/// </summary>
public static partial class GuestCreationRules
{
    /// <summary>Proxmox tasks whose number ("id") is the one being born or freed; "qmclone" carries the source, a restore may be in place.</summary>
    public static readonly IReadOnlyList<string> BirthTaskTypes = ["qmcreate", "vzcreate", "qmdestroy", "vzdestroy"];

    /// <summary>
    ///     History (rrddata) of the current VM only: Proxmox keeps it per number, hence the curves of an old deleted VM with the same number on
    ///     a new VM. A Proxmox point is dated at the start of its interval (average up to the next point): only the points dated at creation or
    ///     later are kept, in time order; unknown creation: all of them. The point whose interval straddles the creation (the minute of the
    ///     change) still mixes in the old VM: removed, like a last point from before the creation (otherwise a new CT would show the RAM of the
    ///     deleted VM, and its "Max 24 h" dated before the creation).
    /// </summary>
    public static IReadOnlyList<T> SinceCreation<T>(IReadOnlyList<T> points, Func<T, DateTimeOffset> time, DateTimeOffset? created)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(time);
        if (created is not { } birth)
            return points;
        return [.. points.Where(p => time(p) >= birth)];
    }

    /// <summary>The most recent of the known dates; null if there is no trace.</summary>
    public static DateTimeOffset? CreatedAt(params IEnumerable<DateTimeOffset?> signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        return signals.Where(s => s is not null).Max();
    }

    /// <summary>
    ///     Proxmox task that opens the current life of this number: creation or deletion finished without error ("OK", "WARNINGS: n"); a
    ///     refused creation ("VM 109 already exists") is not one.
    /// </summary>
    public static bool IsBirthTask(string? type, string? status) =>
        type is not null && BirthTaskTypes.Contains(type, StringComparer.Ordinal) && Succeeded(status);

    /// <summary>Restores, possibly in place: they do not date a birth but replace the VM of the number.</summary>
    public static readonly IReadOnlyList<string> RestoreTaskTypes = ["qmrestore", "vzrestore"];

    /// <summary>
    ///     Creation kept in memory (<paramref name="known" />, read at <paramref name="readAt" />) to read again: a successful birth (creation,
    ///     deletion) more recent than the known creation, or a successful birth or restore finished after the reading (VM replaced under the
    ///     same number). An older task was already counted by the reading: nothing to read again.
    /// </summary>
    public static bool Outdated(GuestCreation known, DateTimeOffset readAt, string? type, string? status, DateTimeOffset? start, DateTimeOffset? end)
    {
        ArgumentNullException.ThrowIfNull(known);
        var birth = IsBirthTask(type, status);
        if (!birth && !(type is not null && RestoreTaskTypes.Contains(type, StringComparer.Ordinal) && Succeeded(status)))
            return false;
        if (birth && start is { } started && (known.Latest is not { } latest || started > latest))
            return true;
        return (end ?? start) is { } done && done > readAt;
    }

    /// <summary>
    ///     Maxima of a number read at <paramref name="readAt" />: a successful creation, deletion or restore of the number finished after this
    ///     reading makes them wrong (those of another VM, "Max 24 h" of a new VM).
    /// </summary>
    public static bool PeaksOutdated(DateTimeOffset readAt, string? type, string? status, DateTimeOffset? start, DateTimeOffset? end) =>
        type is not null && (BirthTaskTypes.Contains(type, StringComparer.Ordinal) || RestoreTaskTypes.Contains(type, StringComparer.Ordinal)) && Succeeded(status)
        && (end ?? start) is { } done && done > readAt;

    private static bool Succeeded(string? status) => status is not null && (status == "OK" || status.StartsWith("WARNINGS", StringComparison.Ordinal));

    /// <summary>Last journal trace that opens the current life of <paramref name="vmId" /> (<see cref="LifeStart" /> without the Proxmox tasks).</summary>
    public static DateTimeOffset? FromAudit(IEnumerable<GuestCreationRow> rows, int vmId) => LifeStart(rows, vmId, []);

    /// <summary>Proxmox tasks that give birth to a VM under a number (the other births, deletions, free it).</summary>
    public static readonly IReadOnlyList<string> CreationTaskTypes = ["qmcreate", "vzcreate"];

    /// <summary>
    ///     Start of the current life of <paramref name="vmId" />: the most recent of the journal births (<see cref="GuestCreatorRules.CreatedVmId" />,
    ///     deletion of the number) and of the Proxmox tasks of the number (<see cref="IsBirthTask" />); null if none. "Take its place" ("Same
    ///     VM"): a restore to this number from a backup of this same number continues the life of the backed-up VM; the deletions done between
    ///     the backup and this return do not count, unless another VM was born under the number meanwhile (life cut: the return is then a birth,
    ///     like a new VM). A new VM on the reused number always opens a new life.
    /// </summary>
    public static DateTimeOffset? LifeStart(IEnumerable<GuestCreationRow> rows, int vmId, IEnumerable<(string? Type, string? Status, DateTimeOffset Start)> tasks)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var journal = rows.ToList();
        var returns = journal.Where(r => GuestCreatorRules.CreatedVmId(r) == vmId && BackupTime(r, vmId) is not null)
            .Select(r => (r.At, Backup: BackupTime(r, vmId)!.Value)).ToList();
        var births = journal.Where(r => r.Action == AuditActions.Destroy && r.EntityId == id).Select(r => (r.At, Creation: false))
            .Concat(journal.Where(r => GuestCreatorRules.CreatedVmId(r) == vmId && BackupTime(r, vmId) is null).Select(r => (r.At, Creation: true)))
            .Concat(tasks.Where(t => IsBirthTask(t.Type, t.Status)).Select(t => (At: t.Start, Creation: CreationTaskTypes.Contains(t.Type!, StringComparer.Ordinal))))
            .ToList();
        // Uncertain backup time (file): a birth that may have preceded it does not cut the life, a deletion that may have followed it does not
        // count; a PBS backup has its exact time.
        var continued = returns.Where(r => !births.Any(b => b.Creation && b.At > r.Backup.Latest && b.At < r.At)).ToList();
        return births.Where(b => b.Creation || !continued.Any(r => b.At > r.Backup.Earliest && b.At <= r.At)).Select(b => b.At)
            .Concat(returns.Except(continued).Select(r => r.At)).Select(t => (DateTimeOffset?)t).Max();
    }

    /// <summary>
    ///     Start of the life of the last VM of a number that is free today (deleted VM): <see cref="LifeStart" /> without the deletions done
    ///     after its last birth or return, which only free the number. Its backups remain its own ("What is left of it"), those of an earlier
    ///     VM with the same number remain earlier ones; null if no birth is known.
    /// </summary>
    public static DateTimeOffset? EndedLifeStart(IEnumerable<GuestCreationRow> rows, int vmId, IEnumerable<(string? Type, string? Status, DateTimeOffset Start)> tasks)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var journal = rows.ToList();
        var known = tasks.ToList();
        var alive = journal.Where(r => GuestCreatorRules.CreatedVmId(r) == vmId).Select(r => (DateTimeOffset?)r.At)
            .Concat(known.Where(t => IsCreationTask(t.Type, t.Status)).Select(t => (DateTimeOffset?)t.Start)).Max();
        return alive is not { } last
            ? null
            : LifeStart(journal.Where(r => !(r.Action == AuditActions.Destroy && r.EntityId == id && r.At > last)), vmId,
                known.Where(t => t.Start <= last || !IsBirthTask(t.Type, t.Status) || IsCreationTask(t.Type, t.Status)));
    }

    private static bool IsCreationTask(string? type, string? status) =>
        IsBirthTask(type, status) && CreationTaskTypes.Contains(type!, StringComparer.Ordinal);

    /// <summary>Tolerated clock gap on the time of a vzdump archive of a file storage, written in the node's local time (unknown time zone).</summary>
    private static readonly TimeSpan _FileArchiveClock = TimeSpan.FromHours(14);

    /// <summary>
    ///     Restore to <paramref name="vmId" /> from a backup of this same number ("archive=…" in the journal: PBS "…:backup/vm/N/heure", file
    ///     "vzdump-qemu-N-aaaa_mm_jj-hh_mm_ss", node local time: at the earliest and at the latest): the time of the backup; null otherwise.
    /// </summary>
    private static (DateTimeOffset Earliest, DateTimeOffset Latest)? BackupTime(GuestCreationRow row, int vmId)
    {
        if (row.Action != AuditActions.Restore || ArchiveRegex().Match(row.Details ?? "") is not { Success: true } archive)
            return null;
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var volume = archive.Groups["vol"].Value.Trim();
        if (GuestRemainsRules.PbsSnapshot(volume) is { } pbs)
            return pbs.BackupId == id ? (pbs.Time, pbs.Time) : null;
        return VzdumpRegex().Match(volume) is { Success: true } file && file.Groups["id"].Value == id
               && DateTime.TryParseExact(file.Groups["at"].Value, "yyyy_MM_dd-HH_mm_ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
               // First or last year of the calendar: no date of a backup, and no margin around it.
               && local.Year is > 1 and < 9999
            ? (new DateTimeOffset(local, TimeSpan.Zero) - _FileArchiveClock, new DateTimeOffset(local, TimeSpan.Zero) + _FileArchiveClock)
            : null;
    }

    [GeneratedRegex(@"(?:^|;)\s*archive=(?<vol>[^;]+)")]
    private static partial Regex ArchiveRegex();

    [GeneratedRegex(@":backup/vzdump-(?:qemu|lxc)-(?<id>\d+)-(?<at>\d{4}_\d{2}_\d{2}-\d{2}_\d{2}_\d{2})\.")]
    private static partial Regex VzdumpRegex();

    /// <summary>
    ///     Backup of the current VM, of an earlier VM, or of unknown origin (no creation date): only the first one is deleted along with the VM.
    ///     Made before a certain birth (journal, task), it is never its own; the <c>PbsSettings.EarlierGuestMarginSeconds</c> margin only
    ///     tolerates the gap of "meta: ctime" (data safety first).
    /// </summary>
    public static BackupOwnership Ownership(DateTimeOffset backupTime, GuestCreation? guestCreated, TimeSpan margin) =>
        guestCreated is null || guestCreated.Unknown ? BackupOwnership.Unknown
        : (guestCreated.Exact is { } exact && backupTime < exact) || (guestCreated.Meta is { } meta && backupTime < meta - margin) ? BackupOwnership.Earlier
        : BackupOwnership.Own;

    /// <summary>Instant before which a backup is not the current VM's (same rule as <see cref="Ownership" />); null: unknown.</summary>
    public static DateTimeOffset? OwnSince(GuestCreation? guestCreated, TimeSpan margin)
    {
        if (guestCreated is null || guestCreated.Unknown)
            return null;
        DateTimeOffset? meta = guestCreated.Meta is { } m ? m - margin : null;
        return guestCreated.Exact is { } exact && (meta is not { } mm || exact >= mm) ? exact : meta;
    }

    /// <summary>
    ///     Backups of a PBS group that go with the VM ("Also delete its backups"): those proven to be the current VM's, not protected, one by
    ///     one; none if the creation date is unknown or if another datacenter writes VMs with the same number into this group
    ///     (<paramref name="mixed" />). The others stay on the PBS.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> Deletable(IEnumerable<(DateTimeOffset Time, bool Protected)> snapshots, GuestCreation? guestCreated,
        TimeSpan margin, bool mixed)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        return mixed
            ? []
            : [.. snapshots.Where(s => !s.Protected && Ownership(s.Time, guestCreated, margin) == BackupOwnership.Own).Select(s => s.Time).OrderBy(t => t)];
    }

    /// <summary>
    ///     Non-PBS backups (folder, NAS, CephFS) that go with the VM: on a file storage, not protected, proven to be the current VM's
    ///     (<see cref="Ownership" />, same rule as PBS); none if the creation date is unknown. Only those whose volume carries the number
    ///     <paramref name="vmId" /> (never the backup of another VM).
    /// </summary>
    public static IReadOnlyList<BackupDto> DeletableFiles(IEnumerable<BackupDto> backups, IReadOnlySet<string> fileStorages, GuestCreation? guestCreated,
        TimeSpan margin, int vmId)
    {
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(fileStorages);
        return
        [
            .. backups.Where(b => fileStorages.Contains(b.Storage) && !b.Protected && GuestRemainsRules.VmIdOf(b.VolId) == vmId
                && Ownership(b.Created, guestCreated, margin) == BackupOwnership.Own)
        ];
    }
}
