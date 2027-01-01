using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Why the snapshot is kept instead of being deleted right away ("0 min"), in the order of the checks.</summary>
public enum SnapshotKeepReason
{
    /// <summary>All is well: the snapshot can be deleted.</summary>
    None,

    UpdateFailed,
    RebootPending,
    NoAgent,
    AgentSilent,
    ExecFailed,

    /// <summary>The job of the update did not reach its end (wilco stopped, cancelled): nothing says the VM is fine.</summary>
    UpdateInterrupted
}

/// <summary>What a deletion planned for its time still targets: only <see cref="Same" /> gets deleted.</summary>
public enum SnapshotExpiryTarget
{
    /// <summary>The snapshot of the row, on the same life of the VM: deleted.</summary>
    Same,

    /// <summary>The VM no longer exists.</summary>
    GuestGone,

    /// <summary>No snapshot of this name anymore.</summary>
    SnapshotGone,

    /// <summary>The number carries another VM, born after the row (number reused): its snapshot of the same name is never deleted.</summary>
    EarlierGuest,

    /// <summary>A snapshot of the same name taken after the row (outside wilco): it is not that one.</summary>
    LaterSnapshot
}

/// <summary>
///     Automatic deletion of the snapshot taken before a package update: chosen delay (0 min, 1 h, 1 day, 7 days, manual or
///     custom in hours), planned time, and decision of the "0 min" (deleted only if the update is over and the QEMU agent answers a ping
///     then runs a simple command). Shared by the API (which revalidates) and the interface.
/// </summary>
public static class SnapshotExpiryRules
{
    /// <summary>The creation task of a snapshot failed: the snapshot does not exist, its planned deletion no longer targets anything.</summary>
    public static bool CreationFailed(TaskState state) => state == TaskState.Error;

    /// <summary>Maximum custom delay, in hours (90 days): beyond that, the snapshot slows backups too much to be "automatic".</summary>
    public const int CustomMaxHours = 2160;

    /// <summary>Choices offered in the window, in order.</summary>
    public static IReadOnlyList<SnapshotAutoDelete> Choices { get; } =
        [SnapshotAutoDelete.Now, SnapshotAutoDelete.Hour, SnapshotAutoDelete.Day, SnapshotAutoDelete.Week, SnapshotAutoDelete.Manual, SnapshotAutoDelete.Custom];

    /// <summary>
    ///     Wait before the deletion: null for "Manual", zero for "0 min" (decided at the end of the update, never scheduled), otherwise
    ///     the delay. A custom delay out of bounds or missing gives null.
    /// </summary>
    public static TimeSpan? Delay(SnapshotAutoDelete mode, int? hours) => mode switch
    {
        SnapshotAutoDelete.Now => TimeSpan.Zero,
        SnapshotAutoDelete.Hour => TimeSpan.FromHours(1),
        SnapshotAutoDelete.Day => TimeSpan.FromDays(1),
        SnapshotAutoDelete.Week => TimeSpan.FromDays(7),
        SnapshotAutoDelete.Custom when hours is >= 1 and <= CustomMaxHours => TimeSpan.FromHours(hours.Value),
        _ => null
    };

    /// <summary>
    ///     Manual deletion of a snapshot: its planned deletions are cancelled as soon as it is sent; they become "planned" again if the task
    ///     ends neither OK nor with warnings (the snapshot still exists).
    /// </summary>
    public static bool RestoreAfterFailedDelete(TaskState finalState) => finalState is not (TaskState.Ok or TaskState.Warning);

    /// <summary>Refusal of a choice: custom delay outside 1 to <see cref="CustomMaxHours" /> h; null if the choice is fine.</summary>
    public static string? Validate(SnapshotAutoDelete mode, int? hours) =>
        !Enum.IsDefined(mode) || (mode == SnapshotAutoDelete.Custom && hours is not (>= 1 and <= CustomMaxHours))
            ? string.Format(CultureInfo.CurrentCulture, Messages.Packages_Auto_Invalid, CustomMaxHours)
            : null;

    /// <summary>
    ///     Refusal of a "Delete after" chosen when creating a snapshot: "0 min" only exists for the package update
    ///     (never scheduled), the rest follows <see cref="Validate" />; null if the choice is fine.
    /// </summary>
    public static string? ValidateAtCreation(SnapshotAutoDelete mode, int? hours) =>
        mode == SnapshotAutoDelete.Now ? Validate(SnapshotAutoDelete.Custom, 0) : Validate(mode, hours);

    /// <summary>Time of the scheduled deletion (delay after the snapshot); null for "Manual" and "0 min" (decided at the end of the update).</summary>
    /// <summary>
    ///     The snapshots with the time of their deletion still planned (the closest one if several): the list shows "deleted on".
    /// </summary>
    public static IReadOnlyList<SnapshotDto> WithDeleteAt(IReadOnlyList<SnapshotDto> snapshots, IEnumerable<(string Snapshot, DateTimeOffset DueAt)> planned)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var dues = planned.GroupBy(p => p.Snapshot, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Min(p => p.DueAt), StringComparer.Ordinal);
        return dues.Count == 0 ? snapshots : [.. snapshots.Select(s => dues.TryGetValue(s.Name, out var due) ? s with { DeleteAt = due, Description = PlannedDescription(s.Description) } : s)];
    }

    /// <summary>
    ///     Description of a snapshot whose deletion is planned: the package update text "à supprimer à la main" (written
    ///     in Proxmox when the snapshot is taken) contradicts the plan, so it is replaced; any other description stays as is.
    /// </summary>
    public static string? PlannedDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return description;
        foreach (var name in new[] { nameof(Messages.Packages_SnapshotDescription), nameof(Messages.Packages_SnapshotDescriptionLxc) })
            foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en") })
                if (string.Equals(description.Trim(), Messages.ResourceManager.GetString(name, culture), StringComparison.Ordinal))
                    return Messages.Packages_SnapshotDescriptionPlanned;
        return description;
    }

    public static DateTimeOffset? DueAt(DateTimeOffset takenAt, SnapshotAutoDelete mode, int? hours) =>
        mode != SnapshotAutoDelete.Now && Delay(mode, hours) is { } delay ? takenAt + delay : null;

    /// <summary>
    ///     Label of the final step of the "0 min": a VM checks its QEMU agent then deletes the snapshot; a container has no agent, the
    ///     snapshot is kept (what the step really does).
    /// </summary>
    public static string AutoCheckStepLabel(bool qemu, string guestName) =>
        string.Format(CultureInfo.CurrentCulture, qemu ? Messages.Packages_Step_AutoCheck : Messages.Packages_Step_AutoCheckLxc, guestName);

    /// <summary>
    ///     Deletion planned for its time: it only targets the snapshot of the same life of the VM. A VM born after the row
    ///     (<see cref="GuestCreationRules.Ownership" />, same rule as the backups of an earlier VM) or a snapshot of the same name taken after the
    ///     row, beyond <paramref name="margin" /> (clocks, snapshot dated by Proxmox just after sending), is never deleted; creation
    ///     date or snapshot time unknown: the row stands.
    /// </summary>
    public static SnapshotExpiryTarget Target(DateTimeOffset plannedAt, GuestCreation? creation, bool snapshotFound, DateTimeOffset? snapshotTime, TimeSpan margin) =>
        GuestCreationRules.Ownership(plannedAt, creation, margin) == BackupOwnership.Earlier ? SnapshotExpiryTarget.EarlierGuest
        : !snapshotFound ? SnapshotExpiryTarget.SnapshotGone
        : snapshotTime is { } taken && taken > plannedAt + margin ? SnapshotExpiryTarget.LaterSnapshot
        : SnapshotExpiryTarget.Same;

    /// <summary>
    ///     Decision of the "0 min": deleted only if the update succeeded, no reboot is still needed (the VM has not
    ///     yet proved that it comes back up), the VM has a QEMU agent, it answers the ping, then runs a simple command. The first check that
    ///     fails gives the reason for keeping the snapshot.
    /// </summary>
    /// <param name="qemu">QEMU VM (a container has no agent).</param>
    /// <param name="updateSucceeded">The update finished without error.</param>
    /// <param name="rebootPending">A reboot is still needed, not done.</param>
    /// <param name="agentPings">The agent ping answered (null: not checked yet).</param>
    /// <param name="execWorks">The simple command ran and returned 0 (null: not checked yet).</param>
    public static SnapshotKeepReason Decide(bool qemu, bool updateSucceeded, bool rebootPending, bool? agentPings, bool? execWorks) =>
        !updateSucceeded ? SnapshotKeepReason.UpdateFailed
        : rebootPending ? SnapshotKeepReason.RebootPending
        : !qemu ? SnapshotKeepReason.NoAgent
        : agentPings != true ? SnapshotKeepReason.AgentSilent
        : execWorks != true ? SnapshotKeepReason.ExecFailed
        : SnapshotKeepReason.None;

    /// <summary>
    ///     Audit action of an automatic deletion entry: "Snapshot deleted" only for the deletion done or attempted; a deletion
    ///     only planned, cancelled or kept is a neutral "Change", never a "deleted" in red.
    /// </summary>
    /// <summary>
    ///     Title of an automatic deletion entry in Its life and Tasks of the VM, taken from its detail: planned, kept or cancelled say what
    ///     happened ("Snapshot "avant-maj-0811-141200" kept: no QEMU agent"), never "Delete the snapshot"; deleted or failed:
    ///     the action and the snapshot name. Null for another entry.
    /// </summary>
    public static string? AuditTitle(string actionTitle, string? detailParts)
    {
        if (Localization.AuditDetail.FromJson(detailParts) is not { Parts: [{ Key: { } key, Args: { Count: > 2 } args } part, ..] })
            return null;
        if (key is nameof(Messages.Packages_Auto_Audit_Deleted) or nameof(Messages.Packages_Auto_Audit_Failed))
            return $"{actionTitle} « {args[2].ToString()} »";
        if (key is not (nameof(Messages.Packages_Auto_Audit_Planned) or nameof(Messages.Packages_Auto_Audit_Kept) or nameof(Messages.Packages_Auto_Audit_Cancelled)))
            return null;
        // "web-01 (101) : snapshot …": the VM is already the one of the page, the title starts after it.
        var text = part.Render(null);
        var colon = text.IndexOf(':', Math.Max(0, text.IndexOf(')', StringComparison.Ordinal)));
        var title = colon < 0 ? text : text[(colon + 1)..].Trim();
        return title.Length == 0 ? null : char.ToUpper(title[0], CultureInfo.CurrentCulture) + title[1..];
    }

    /// <summary>Snapshot name of an "automatic deletion planned" entry (log detail); null for any other entry.</summary>
    public static string? PlannedSnapshotOf(string? detailParts) =>
        Localization.AuditDetail.FromJson(detailParts) is { Parts: [{ Key: nameof(Messages.Packages_Auto_Audit_Planned), Args: { Count: > 2 } args }, ..] } ? args[2].ToString() : null;

    /// <summary>
    ///     Snapshot name of an entry that follows the planned deletion: kept, cancelled, deleted or failed (log detail); null for any other
    ///     entry.
    /// </summary>
    public static string? AutoOutcomeSnapshotOf(string? detailParts) =>
        Localization.AuditDetail.FromJson(detailParts) is { Parts: [{ Key: { } key, Args: { Count: > 2 } args }, ..] }
        && key is nameof(Messages.Packages_Auto_Audit_Kept) or nameof(Messages.Packages_Auto_Audit_Cancelled) or nameof(Messages.Packages_Auto_Audit_Deleted)
            or nameof(Messages.Packages_Auto_Audit_Failed) ? args[2].ToString() : null;

    /// <summary>Manual deletion entry of snapshot <paramref name="snapshot" /> (detail "snapshot « s1 »"), never an automatic deletion.</summary>
    public static bool IsManualDeletionOf(string action, string? detailParts, string? details, string snapshot)
    {
        if (action != AuditActions.SnapshotDelete)
            return false;
        var automatic = Localization.AuditDetail.FromJson(detailParts) is { Parts: [{ Key: { } key }, ..] } && key.StartsWith("Packages_Auto_Audit_", StringComparison.Ordinal);
        return !automatic && details?.Contains($"« {snapshot} »", StringComparison.Ordinal) == true;
    }

    /// <summary>
    ///     Snapshot taken before an update, at its set time: true to delete it (update finished), false to keep it (interrupted, failed,
    ///     cancelled, or job unknown), null while the update is still running.
    /// </summary>
    public static bool? UpdateFinished(JobState? job) => job switch
    {
        JobState.Ok or JobState.Warning => true,
        JobState.Pending or JobState.Running or JobState.Waiting => null,
        _ => false
    };

    public static string AuditActionOf(bool deletionDoneOrTried) => deletionDoneOrTried ? AuditActions.SnapshotDelete : AuditActions.Update;

    /// <summary>Sentence of the kept snapshot (job summary, audit).</summary>
    public static string KeptText(SnapshotKeepReason reason) => reason switch
    {
        SnapshotKeepReason.UpdateFailed => Messages.Packages_Auto_Kept_UpdateFailed,
        SnapshotKeepReason.RebootPending => Messages.Packages_Auto_Kept_RebootPending,
        SnapshotKeepReason.NoAgent => Messages.Packages_Auto_Kept_NoAgent,
        SnapshotKeepReason.AgentSilent => Messages.Packages_Auto_Kept_AgentSilent,
        SnapshotKeepReason.ExecFailed => Messages.Packages_Auto_Kept_ExecFailed,
        SnapshotKeepReason.UpdateInterrupted => Messages.Packages_Auto_Kept_UpdateInterrupted,
        _ => ""
    };

    /// <summary>Choice of the setting ("manuel", "maintenant", "1h", "1j", "7j"); Manual if it is unknown.</summary>
    public static SnapshotAutoDelete FromSetting(string? value) => value switch
    {
        PaquetsSettings.AutoNow => SnapshotAutoDelete.Now,
        PaquetsSettings.AutoHour => SnapshotAutoDelete.Hour,
        PaquetsSettings.AutoDay => SnapshotAutoDelete.Day,
        PaquetsSettings.AutoWeek => SnapshotAutoDelete.Week,
        _ => SnapshotAutoDelete.Manual
    };

    /// <summary>Label of a choice ("0 min", "1 h", "1 day", "7 days", "Manual", "36 h").</summary>
    public static string Label(SnapshotAutoDelete mode, int? hours = null) => mode switch
    {
        SnapshotAutoDelete.Now => T("Après MAJ"),
        SnapshotAutoDelete.Hour => T("1 h"),
        SnapshotAutoDelete.Day => T("1 jour"),
        SnapshotAutoDelete.Week => T("7 jours"),
        SnapshotAutoDelete.Custom => T("{0} h", hours ?? 0),
        _ => T("Manuel")
    };
}
