using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Its life" of a VM (pure core): built on the Proxmox tasks of the number (creation, running, migration, backup, snapshot…, with their
///     real state), cut to the life of this VM (after the deletion of an earlier VM with the same number, from its creation, up to its
///     deletion), oldest first. Rule: its life is based on Proxmox; an entry of the wilco journal only enriches its Proxmox task (same
///     UPID; without a noted UPID, that of the same number and same action): author, operation number, action, never changing its state; it
///     is never joined to another task because it shares the operation number (for example a failed package update hidden inside the green
///     snapshot of the same operation); a wilco action without a Proxmox task (package update over the SSH key) has its own line with its
///     real outcome (<see cref="StateOf" />, same rule as the Audit page), never green by default.
/// </summary>
public static class GuestLifeStoryRules
{
    /// <summary>Milestones kept on the timeline; beyond that, the creation, the deletion and the most recent ones.</summary>
    public const int MilestonesShown = 8;

    /// <summary>Events listed before "See all".</summary>
    public const int ListShown = 20;

    /// <summary>Family of a Proxmox task.</summary>
    public static GuestLifeEntryKind KindOfTask(string? type) => type switch
    {
        "qmcreate" or "vzcreate" => GuestLifeEntryKind.Creation,
        "qmstart" or "qmstop" or "qmshutdown" or "qmreboot" or "qmreset" or "qmsuspend" or "qmresume" or "qmpause"
            or "vzstart" or "vzstop" or "vzshutdown" or "vzreboot" or "vzsuspend" or "vzresume" => GuestLifeEntryKind.Power,
        "qmigrate" or "vzmigrate" or "hamigrate" or "harelocate" => GuestLifeEntryKind.Migration,
        "vzdump" => GuestLifeEntryKind.Backup,
        "qmsnapshot" or "qmrollback" or "qmdelsnapshot" or "vzsnapshot" or "vzrollback" or "vzdelsnapshot" => GuestLifeEntryKind.Snapshot,
        "qmrestore" or "vzrestore" => GuestLifeEntryKind.Restore,
        "qmclone" or "vzclone" => GuestLifeEntryKind.Clone,
        "qmdestroy" or "vzdestroy" => GuestLifeEntryKind.Deletion,
        "vncproxy" or "spiceproxy" or "termproxy" or "vncshell" or "spiceshell" => GuestLifeEntryKind.Console,
        "qmconfig" or "vzconfig" or "qmmove" or "move_volume" or "qmresize" or "resize" or "qmtemplate" or "vztemplate" => GuestLifeEntryKind.Configuration,
        _ => GuestLifeEntryKind.Other
    };

    /// <summary>Family of a wilco journal action on the VM.</summary>
    public static GuestLifeEntryKind KindOfAction(string? action) => action switch
    {
        AuditActions.VmCreate => GuestLifeEntryKind.Creation,
        AuditActions.Start or AuditActions.Shutdown or AuditActions.Stop or AuditActions.Reboot or AuditActions.Reset or AuditActions.Suspend
            or AuditActions.Resume => GuestLifeEntryKind.Power,
        AuditActions.Migrate => GuestLifeEntryKind.Migration,
        AuditActions.Backup or AuditActions.BackupDelete or AuditActions.BackupFileDownload or AuditActions.BackupFileRestore => GuestLifeEntryKind.Backup,
        AuditActions.SnapshotCreate or AuditActions.SnapshotRollback or AuditActions.SnapshotDelete => GuestLifeEntryKind.Snapshot,
        AuditActions.Restore => GuestLifeEntryKind.Restore,
        AuditActions.Clone => GuestLifeEntryKind.Clone,
        AuditActions.Destroy => GuestLifeEntryKind.Deletion,
        AuditActions.Console => GuestLifeEntryKind.Console,
        _ => GuestLifeEntryKind.Configuration
    };

    /// <summary>Timeline milestone: creation, migration, restore, deletion (successful ones).</summary>
    public static bool IsMilestone(GuestLifeEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.State is TaskState.Ok or TaskState.Warning
               && entry.Kind is GuestLifeEntryKind.Creation or GuestLifeEntryKind.Migration or GuestLifeEntryKind.Restore or GuestLifeEntryKind.Deletion;
    }

    /// <summary>
    ///     The life of VM number <paramref name="vmId" />: <paramref name="tasks" /> (Proxmox, live and archive) and <paramref name="journal" />
    ///     (wilco: entries of the number, and births that mention it, clone "100 → 109") merged, cut between the deletion of an earlier VM with
    ///     the same number (excluded) and the deletion of this one (<paramref name="gone" />, included). Creation: the most precise birth (task
    ///     or journal), otherwise <paramref name="createdAt" /> ("meta: ctime") added at the head.
    /// </summary>
    public static GuestLifeStoryDto Merge(int vmId, IEnumerable<TaskDto> tasks, IEnumerable<AuditEntryDto> journal, DateTimeOffset? createdAt, bool gone,
        IEnumerable<TaskDto>? births = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(journal);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var entries = new List<GuestLifeEntryDto>();
        var byUpid = new Dictionary<string, int>(StringComparer.Ordinal);
        var byOperation = new Dictionary<string, int>(StringComparer.Ordinal);
        // Clone: the qmclone task carries the number of the source; it is the birth of this VM ("Created by cloning 108").
        var born = (births ?? []).Select(t => (Task: t, Source: t.TargetId));
        // HA migration: the request and its real migration make a single point; wilco's internal reads (console opened by the application with
        // nobody behind it, "Terminal · failed") are not the life of the VM.
        // A console opened by the application's token with no person noted stays hidden, unless a journal opening claims it.
        var folded = HaMigrationTaskRules.Fold(tasks.Where(t => t.TargetId is null || t.TargetId == id), dropReal: true)
            .Where(t => !(KindOfTask(t.Type) == GuestLifeEntryKind.Console && t.State == TaskState.Error)).ToList();
        bool Hidden(TaskDto t) => KindOfTask(t.Type) == GuestLifeEntryKind.Console && t.ByApplication && t.RequestedBy is null;
        var hiddenConsoles = folded.Where(Hidden).Select(t => EntryOf(t, null)).ToList();
        foreach (var (task, source) in folded.Where(t => !Hidden(t)).Select(t => (Task: t, Source: (string?)null)).Concat(born)
                     .DistinctBy(t => t.Task.Upid).OrderBy(t => t.Task.StartedAt))
        {
            byUpid[task.Upid] = entries.Count;
            if (task.OperationNumber is { } number)
                byOperation.TryAdd(number, entries.Count);
            entries.Add(EntryOf(task, source));
        }

        var rows = journal.DistinctBy(r => r.Id).ToList();
        foreach (var row in rows.OrderBy(r => r.Timestamp))
        {
            var own = row.EntityId == id;
            var birth = !own && GuestCreatorRules.CreatedVmId(new GuestCreationRow(row.Id, row.Action, row.UserId, row.DatacenterId ?? "", row.EntityId, row.Details)) == vmId;
            if (!own && !birth)
                continue;
            var kind = birth ? GuestLifeEntryKind.Creation : KindOfAction(row.Action);
            // A console that could not open (failure) is not the life of the VM: it stays in the journal.
            if (kind == GuestLifeEntryKind.Console && !row.Success)
                continue;
            // Console opening (otherwise two lines per opening): never its own line; it enriches the VM's termproxy/vncproxy task opened at the
            // same time (author, operation number), otherwise it vanishes (internal console already discarded, task outside the list).
            if (kind == GuestLifeEntryKind.Console)
            {
                var console = ConsoleTaskOf(entries, row);
                if (console is null && ConsoleTaskOf(hiddenConsoles, row) is { } hidden)
                {
                    console = entries.Count;
                    entries.Add(hiddenConsoles[hidden]);
                    hiddenConsoles.RemoveAt(hidden);
                }

                if (console is { } index)
                    entries[index] = entries[index] with
                    {
                        Action = row.Action, EntityType = row.EntityType, Title = TitleOf(row), By = NullIfEmpty(row.UserEmail) ?? entries[index].By, Wilco = true,
                        Operation = entries[index].Operation ?? (row.OperationNumber is { } number ? OperationNumber.ShortOf(number) : null)
                    };
                continue;
            }

            var target = kind == GuestLifeEntryKind.Migration ? GuestRemainsRules.MigrationTarget(row.Details) : null;
            // Joined to its Proxmox task: same UPID; without a noted UPID (migration), the task of the same number and same action (family). Never
            // another task of the same number (snapshot of a package update).
            var match = row.Upid is { } upid ? byUpid.GetValueOrDefault(upid, -1)
                : row.OperationNumber is { } op && byOperation.TryGetValue(op, out var o) && entries[o].Kind == kind ? o : -1;
            if (match >= 0)
            {
                var task = entries[match];
                entries[match] = task with
                {
                    Action = row.Action, EntityType = row.EntityType, Title = TitleOf(row), By = NullIfEmpty(row.UserEmail) ?? task.By, Wilco = true,
                    Target = target ?? task.Target,
                    Operation = task.Operation ?? (row.OperationNumber is { } number ? OperationNumber.ShortOf(number) : null),
                    Kind = birth ? GuestLifeEntryKind.Creation : task.Kind,
                    Source = task.Source ?? (birth && row.Action == AuditActions.Clone ? NullIfEmpty(row.EntityId) : null)
                };
                continue;
            }

            entries.Add(new GuestLifeEntryDto
            {
                At = row.Timestamp, Kind = kind, Action = row.Action, EntityType = row.EntityType, Title = TitleOf(row), By = NullIfEmpty(row.UserEmail),
                State = StateOf(row), Upid = row.Upid, Target = target, Wilco = true,
                Source = birth && row.Action == AuditActions.Clone ? NullIfEmpty(row.EntityId) : null,
                Operation = row.OperationNumber is { } n ? OperationNumber.ShortOf(n) : null, AuditId = row.Id
            });
        }

        DropSupersededPlans(entries, rows.Where(r => r.EntityId == id).ToList());
        return Cut(entries, createdAt, gone);
    }

    /// <summary>
    ///     "Snapshot « s1 » à supprimer automatiquement le …", written at scheduling: as soon as a follow-up exists for the same snapshot (kept,
    ///     cancelled, deleted automatically, failed, or deleted by hand), this entry disappears: one card per snapshot, its last state.
    /// </summary>
    private static void DropSupersededPlans(List<GuestLifeEntryDto> entries, List<AuditEntryDto> own)
    {
        foreach (var plan in own.Where(r => SnapshotExpiryRules.PlannedSnapshotOf(r.DetailParts) is not null))
        {
            var snapshot = SnapshotExpiryRules.PlannedSnapshotOf(plan.DetailParts)!;
            var followed = own.Any(r => r.Timestamp >= plan.Timestamp && r.Id != plan.Id
                && (SnapshotExpiryRules.AutoOutcomeSnapshotOf(r.DetailParts) == snapshot || r.Success && SnapshotExpiryRules.IsManualDeletionOf(r.Action, r.DetailParts, r.Details, snapshot)));
            if (followed)
                entries.RemoveAll(e => e.AuditId == plan.Id);
        }
    }

    private static GuestLifeEntryDto EntryOf(TaskDto task, string? source) => new()
    {
        At = task.StartedAt, Kind = source is null ? KindOfTask(task.Type) : GuestLifeEntryKind.Creation, Source = source, TaskType = task.Type,
        By = task.RequestedBy ?? NullIfEmpty(task.ProxmoxUser),
        // Stopped before its end: neither a birth nor a deletion, it cuts nothing.
        State = TaskExitRules.IsInterrupted(task.ExitStatus) ? TaskState.Error : task.State, Upid = task.Upid, UpidText = task.UpidText, Node = task.Node, Wilco = task.RequestedBy is not null, Proxmox = !task.IsLocal,
        Operation = task.OperationNumber is { } n ? OperationNumber.ShortOf(n) : null
    };

    /// <summary>Tolerated gap between the opening of a console noted in the journal and the start of its termproxy/vncproxy task.</summary>
    public static readonly TimeSpan ConsoleSlack = TimeSpan.FromSeconds(30);

    // Console task of the VM matching a journal opening: same UPID, otherwise the closest within ConsoleSlack, not yet joined.
    private static int? ConsoleTaskOf(List<GuestLifeEntryDto> entries, AuditEntryDto row)
    {
        var candidates = entries.Select((e, i) => (Entry: e, Index: i))
            .Where(c => c.Entry.Kind == GuestLifeEntryKind.Console && c.Entry.AuditId is null && c.Entry.Action is null && c.Entry.Upid is not null)
            .ToList();
        if (row.Upid is { Length: > 0 } upid && candidates.FirstOrDefault(c => c.Entry.Upid == upid) is { Entry: not null } same)
            return same.Index;
        return candidates.Where(c => (c.Entry.At - row.Timestamp).Duration() <= ConsoleSlack)
            .OrderBy(c => (c.Entry.At - row.Timestamp).Duration()).Select(c => (int?)c.Index).FirstOrDefault();
    }

    /// <summary>Prefix of the identifier of a wilco action without a task or a bar ("LOCAL:wilco-42", number of the journal entry): never a UPID.</summary>
    public const string WilcoOnlyPrefix = TaskDto.LocalPrefix + "wilco-";

    /// <summary>
    ///     wilco actions without a Proxmox task for VM number <paramref name="vmId" /> (Tasks tab of the page: a failed package update stays
    ///     there): exactly the own lines of <see cref="Merge" /> ("Its life": joined to no task of <paramref name="tasks" />, no failed console)
    ///     whose entry has no Proxmox UPID (none, or that of a local bar), after <paramref name="after" /> (last deletion of the number). Each one
    ///     becomes a local task (<see cref="TaskDto.IsLocal" />: no Proxmox log, no stop) with the journal outcome (<see cref="StateOf" />).
    /// </summary>
    public static IReadOnlyList<TaskDto> WilcoOnlyTasks(int vmId, string datacenterId, string datacenterName, IEnumerable<TaskDto> tasks,
        IEnumerable<AuditEntryDto> journal, DateTimeOffset? after)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(journal);
        var rows = journal.Where(r => after is not { } cut || r.Timestamp > cut).DistinctBy(r => r.Id).ToDictionary(r => r.Id);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return
        [
            .. Merge(vmId, tasks, rows.Values, null, false).Entries
                .Where(e => e.AuditId is { } key && rows[key].EntityId == id && (string.IsNullOrEmpty(rows[key].Upid) || rows[key].Upid!.StartsWith(TaskDto.LocalPrefix, StringComparison.Ordinal)))
                .Select(e => ToTask(rows[e.AuditId!.Value], e, datacenterId, datacenterName, id))
        ];
    }

    private static TaskDto ToTask(AuditEntryDto row, GuestLifeEntryDto entry, string datacenterId, string datacenterName, string vmId)
    {
        var state = StateOf(row);
        var title = entry.Title ?? ActionTitle(row.Action, row.EntityType);
        return new TaskDto
        {
            Upid = string.IsNullOrEmpty(row.Upid) ? WilcoOnlyPrefix + row.Id.ToString(CultureInfo.InvariantCulture) : row.Upid, DatacenterId = datacenterId,
            DatacenterName = datacenterName, Node = "", TargetId = vmId, TargetName = NullIfEmpty(row.EntityName), ByApplication = true,
            RequestedBy = NullIfEmpty(row.UserEmail), RequestedById = NullIfEmpty(row.UserId), OperationNumber = row.OperationNumber,
            Description = entry.Target is { } target ? $"{title} → {target}" : title, StartedAt = row.Timestamp, State = state,
            EndedAt = EndOf(row, state),
            ExitStatus = state switch { TaskState.Error => ErrorOf(row), TaskState.Running => null, _ => "OK" }
        };
    }

    // End of an action: running, none; tracked (local bar), the time its outcome was reported (its noted duration only measures the launch,
    // "0 s" for 3 min), unknown without a report; otherwise (immediate action) the start plus the duration of the call.
    private static DateTimeOffset? EndOf(AuditEntryDto row, TaskState state) =>
        state == TaskState.Running ? null
        : row.CompletedAt is { } completed ? (completed < row.Timestamp ? row.Timestamp : completed)
        : row.Upid is { Length: > 0 } ? null
        : row.Timestamp.AddMilliseconds(Math.Max(0, row.DurationMs));

    // Message of a failure: the reported outcome ("repositories unreachable"), otherwise the detail of the entry; never a mere state name.
    private static string? ErrorOf(AuditEntryDto row) =>
        new[] { row.TaskStatus, row.Details }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s) && !Enum.TryParse<TaskState>(s.Trim(), true, out _)
                                                                 && !string.Equals(s.Trim(), "OK", StringComparison.OrdinalIgnoreCase));

    // Title derived from the detail (automatic deletion of a snapshot planned, kept, cancelled, done); null: that of the action.
    private static string? TitleOf(AuditEntryDto row) => SnapshotExpiryRules.AuditTitle(ActionTitle(row.Action, row.EntityType), row.DetailParts);

    /// <summary>Name of a journal action ("Update packages"): that of the operation catalog, otherwise that of the Audit page.</summary>
    public static string ActionTitle(string action, string? entityType) =>
        OperationCodes.ForAudit(action, entityType ?? "") is { } code && OperationCatalog.FunctionLabel(code) is { } label
            ? OperationCatalog.Capitalized(label)
            : AuditDisplay.ActionLabel(action);

    /// <summary>
    ///     UPIDs of the successful clones that gave birth to VM number <paramref name="vmId" /> (wilco journal, "108 → 141053") after
    ///     <paramref name="after" /> (deletion of the earlier VM of the number): the qmclone task carries the number of the source, not its own.
    /// </summary>
    public static IReadOnlyList<AuditEntryDto> CloneBirths(int vmId, IEnumerable<AuditEntryDto> journal, DateTimeOffset? after)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return [.. journal.Where(r => r.Action == AuditActions.Clone && r.EntityId != id && r.Upid is { Length: > 0 } && (after is not { } a || r.Timestamp > a)
                                      && GuestCreatorRules.CreatedVmId(new GuestCreationRow(r.Id, r.Action, r.UserId, r.DatacenterId ?? "", r.EntityId, r.Details)) == vmId)
            .DistinctBy(r => r.Upid)];
    }

    /// <summary>Cuts to the life of this VM and adds its creation read in "meta: ctime" when no birth is known.</summary>
    private static GuestLifeStoryDto Cut(List<GuestLifeEntryDto> entries, DateTimeOffset? createdAt, bool gone)
    {
        var sorted = entries.OrderBy(e => e.At).ToList();
        var deletions = sorted.Where(e => e.Kind == GuestLifeEntryKind.Deletion && e.State is TaskState.Ok or TaskState.Warning)
            .Select(e => e.At).Distinct().OrderDescending().ToList();
        // Deleted: its life ends at the last deletion (included) and starts after the previous one; running: after the last one.
        DateTimeOffset? end = gone && deletions.Count > 0 ? deletions[0] : null;
        DateTimeOffset? after = gone ? deletions.Skip(1).Select(d => (DateTimeOffset?)d).FirstOrDefault() : deletions.Select(d => (DateTimeOffset?)d).FirstOrDefault();
        var life = sorted.Where(e => (after is not { } a || e.At > a) && (end is not { } z || e.At <= z)).ToList();
        // Most recent birth of this life (task or journal), otherwise "meta: ctime"; nothing older than it (minus the margin).
        var birth = life.Where(e => e.Kind == GuestLifeEntryKind.Creation && e.State is TaskState.Ok or TaskState.Warning).Select(e => (DateTimeOffset?)e.At).Max();
        var created = birth ?? (createdAt is { } c && (after is not { } a2 || c > a2) && (end is not { } z2 || c <= z2) ? c : null);
        if (created is { } from)
            life = [.. life.Where(e => e.At >= from - ClientRules.CreationSlack)];
        if (birth is null && created is { } meta)
            life.Insert(0, new GuestLifeEntryDto { At = meta, Kind = GuestLifeEntryKind.Creation, Proxmox = true });
        return new GuestLifeStoryDto([.. life.OrderBy(e => e.At)], created, end);
    }

    /// <summary>
    ///     Timeline milestones (<see cref="IsMilestone" />), oldest first; beyond <see cref="MilestonesShown" />, the creation, the deletion and
    ///     the most recent ones in between.
    /// </summary>
    public static IReadOnlyList<GuestLifeEntryDto> Milestones(IEnumerable<GuestLifeEntryDto> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var all = entries.Where(IsMilestone).OrderBy(e => e.At).ToList();
        if (all.Count <= MilestonesShown)
            return all;
        var first = all[0].Kind == GuestLifeEntryKind.Creation ? all[0] : null;
        var last = all[^1].Kind == GuestLifeEntryKind.Deletion ? all[^1] : null;
        var middle = all.Where(e => e != first && e != last).TakeLast(MilestonesShown - (first is null ? 0 : 1) - (last is null ? 0 : 1));
        return [.. new[] { first }.OfType<GuestLifeEntryDto>().Concat(middle).Concat(new[] { last }.OfType<GuestLifeEntryDto>())];
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    ///     Name of the source of a clone ("Created by cloning ve1-cli (108)"): the one the journal noted at cloning time (the number may have
    ///     served another VM since), otherwise that of the inventory (<paramref name="inventory" />, number → name); an unknown source keeps its
    ///     number alone.
    /// </summary>
    public static GuestLifeStoryDto NameSources(GuestLifeStoryDto story, IEnumerable<AuditEntryDto> journal, IReadOnlyDictionary<string, string> inventory)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(inventory);
        var noted = journal.Where(r => r.Action == AuditActions.Clone && !string.IsNullOrWhiteSpace(r.EntityName)).OrderByDescending(r => r.Timestamp)
            .DistinctBy(r => r.EntityId).ToDictionary(r => r.EntityId, r => r.EntityName!, StringComparer.Ordinal);
        if (story.Entries.All(e => e.Source is null))
            return story;
        return story with
        {
            Entries = [.. story.Entries.Select(e => e.Source is { } source && (noted.GetValueOrDefault(source) ?? inventory.GetValueOrDefault(source)) is { Length: > 0 } name
                ? e with { SourceName = name }
                : e)]
        };
    }

    /// <summary>Restricted account: the source of a clone outside its scope is neither named nor numbered ("created on …").</summary>
    public static GuestLifeStoryDto HideForeignSources(GuestLifeStoryDto story, Func<int, bool> covers)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(covers);
        return story with
        {
            Entries = [.. story.Entries.Select(e => e.Source is { } source
                && !(int.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && covers(id))
                    ? e with { Source = null, SourceName = null }
                    : e)]
        };
    }

    /// <summary>
    ///     State of an action read from the journal: failure, running as long as the outcome of its task is not reported (package update
    ///     launched then tracked: not "succeeded" at launch if it fails afterwards), otherwise succeeded.
    /// </summary>
    public static TaskState StateOf(AuditEntryDto row) =>
        !row.Success ? TaskState.Error : row.TaskStatus == nameof(TaskState.Running) ? TaskState.Running : TaskState.Ok;
}
