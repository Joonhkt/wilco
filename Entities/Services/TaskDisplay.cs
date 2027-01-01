using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Tasks by state (tiles of the Tasks page).</summary>
public sealed record TaskCounts(int Running, int Ok, int Warning, int Error);

/// <summary>
///     Display of a Proxmox or PBS task (pure core, tested): French label of its type ("vzdump" → "Sauvegarde"), label of the
///     row, short start time, duration, error message, and count by state.
/// </summary>
public static class TaskDisplay
{
    /// <summary>"Origin" filter of Tasks: all, launched from the application, or from Proxmox (outside the application).</summary>
    public const string OriginApp = "app";

    /// <summary>"Proxmox" origin: task that nobody launched from the application (scheduled, Proxmox console or API).</summary>
    public const string OriginProxmox = "proxmox";

    /// <summary>A task launched from the application has a requester; any other origin value (empty, unknown) keeps everything.</summary>
    public static bool MatchesOrigin(string? origin, string? requestedBy) => origin switch
    {
        OriginApp => requestedBy is not null,
        OriginProxmox => requestedBy is null,
        _ => true
    };

    private static readonly HashSet<string> _ServiceNoiseTypes = new(StringComparer.Ordinal) { "srvstart", "srvstop", "srvrestart", "srvreload" };

    /// <summary>
    ///     Service noise: repetitive task of a node service ("Service reload" on networking) that nobody has
    ///     launched from the application; hidden by default in Tasks, a switch shows it. Only when it has succeeded: a failure, a
    ///     warning or a running task is always visible (a service that does not restart must be readable, and the error count must match).
    /// </summary>
    public static bool IsServiceNoise(string? type, string? requestedBy, TaskState state) =>
        state == TaskState.Ok && requestedBy is null && type is not null && _ServiceNoiseTypes.Contains(type);

    /// <summary>Label of the Proxmox / PBS type (qmstart, vzdump, garbage_collection…); null for an unknown type (displayed as is).</summary>
    public static string? TypeLabel(string? type) => type switch
    {
        "qmstart" or "vzstart" => Messages.TaskType_Start,
        "qmstop" or "vzstop" => Messages.TaskType_Stop,
        "qmshutdown" or "vzshutdown" => Messages.TaskType_Shutdown,
        "qmreboot" or "vzreboot" => Messages.TaskType_Reboot,
        "qmreset" => Messages.TaskType_Reset,
        "qmsuspend" or "vzsuspend" or "qmpause" => Messages.TaskType_Suspend,
        "qmresume" or "vzresume" => Messages.TaskType_Resume,
        "qmigrate" or "vzmigrate" => Messages.TaskType_Migrate,
        "qmclone" or "vzclone" => Messages.TaskType_Clone,
        "qmcreate" or "vzcreate" => Messages.TaskType_Create,
        "qmdestroy" or "vzdestroy" => Messages.TaskType_Destroy,
        "qmrestore" or "vzrestore" => Messages.TaskType_Restore,
        "qmsnapshot" or "vzsnapshot" => Messages.TaskType_Snapshot,
        "qmrollback" or "vzrollback" => Messages.TaskType_Rollback,
        "qmdelsnapshot" or "vzdelsnapshot" => Messages.TaskType_DeleteSnapshot,
        "qmmove" or "move_volume" => Messages.TaskType_MoveDisk,
        "qmresize" or "resize" => Messages.TaskType_Resize,
        "qmtemplate" or "vztemplate" => Messages.TaskType_Template,
        "vzconfig" => Messages.TaskType_Config,
        "vncproxy" or "spiceproxy" => Messages.TaskType_Console,
        "vncshell" or "spiceshell" or "termproxy" => Messages.TaskType_Shell,
        "vzdump" or "backup" => Messages.TaskType_Backup,
        "hamigrate" => Messages.TaskType_HaMigrate,
        "harelocate" => Messages.TaskType_HaRelocate,
        "aptupdate" => Messages.TaskType_AptUpdate,
        "startall" => Messages.TaskType_StartAll,
        "stopall" => Messages.TaskType_StopAll,
        "migrateall" => Messages.TaskType_MigrateAll,
        "suspendall" => Messages.TaskType_SuspendAll,
        "srvstart" => Messages.TaskType_ServiceStart,
        "srvstop" => Messages.TaskType_ServiceStop,
        "srvrestart" => Messages.TaskType_ServiceRestart,
        "srvreload" => Messages.TaskType_ServiceReload,
        "download" => Messages.TaskType_Download,
        "imgcopy" => Messages.TaskType_ImageCopy,
        "imgdel" => Messages.TaskType_ImageDelete,
        "cephcreateosd" => Messages.TaskType_CephOsdCreate,
        "cephdestroyosd" => Messages.TaskType_CephOsdDestroy,
        "cephcreatemon" => Messages.TaskType_CephMonCreate,
        "cephdestroymon" => Messages.TaskType_CephMonDestroy,
        "cephcreatepool" => Messages.TaskType_CephPoolCreate,
        "cephdestroypool" => Messages.TaskType_CephPoolDestroy,
        "cephsetpool" => Messages.TaskType_CephPoolSet,
        "cephsetflags" => Messages.TaskType_CephFlags,
        "push_file" => Messages.TaskType_PushFile,
        "zfscreate" or "lvmcreate" or "lvmthincreate" or "dircreate" => Messages.TaskType_DiskCreate,
        "wipedisk" => Messages.TaskType_DiskWipe,
        "lvmremove" => Messages.TaskType_LvmRemove,
        "diskinit" => Messages.TaskType_DiskInit,
        "acmenewcert" or "acmerenew" or "acmerevoke" => Messages.TaskType_Certificate,
        "reader" => Messages.TaskType_PbsReader,
        "garbage_collection" => Messages.TaskType_PbsGc,
        "verify" or "verificationjob" or "verify_group" or "verify_snapshot" => Messages.TaskType_PbsVerify,
        "prune" or "prunejob" => Messages.TaskType_PbsPrune,
        "sync" or "syncjob" => Messages.TaskType_PbsSync,
        "logrotate" => Messages.TaskType_LogRotate,
        "reloadnetworkall" => Messages.TaskType_ReloadNetwork,
        "qmconfig" => Messages.TaskType_VmConfig,
        _ => null
    };

    /// <summary>Author in plain words: the person who launched it here, otherwise the Proxmox account in business terms ("Proxmox", "token …").</summary>
    public static string Who(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.RequestedBy is { Length: > 0 } by ? PersonNames.Display(by) : PersonNames.ProxmoxUser(task.ProxmoxUser);
    }

    /// <summary>Target in plain words: the VM name if known, otherwise its number (or the raw target).</summary>
    public static string? Target(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.TargetName ?? task.TargetId;
    }

    /// <summary>Label of a row: that of the application (task launched here), otherwise that of the type, otherwise the raw type.</summary>
    public static string Title(TaskDto task) =>
        FrenchText.Elide(!string.IsNullOrWhiteSpace(task.Description) ? task.Description : TypeLabel(task.Type) ?? task.Type);

    /// <summary>
    ///     "Step of an operation" badge: the job title, except when it repeats the row (its target or label is already there, as
    ///     for a creation or a deletion); null: the badge only says "View the operation".
    /// </summary>
    public static string? JobPill(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.JobTitle is not { Length: > 0 } job)
            return null;
        var line = Title(task);
        var repeats = (task.TargetName is { Length: > 0 } name && job.Contains(name, StringComparison.OrdinalIgnoreCase))
                      || job.Contains(line, StringComparison.OrdinalIgnoreCase) || line.Contains(job, StringComparison.OrdinalIgnoreCase);
        return repeats ? null : job;
    }

    /// <summary>Label on the page of node <paramref name="node" />: without the node of the page at the start ("pve-node-02: Restart osd.5").</summary>
    public static string TitleOn(TaskDto task, string node)
    {
        var title = Title(task);
        var prefix = $"{node} : ";
        return title.StartsWith(prefix, StringComparison.Ordinal) && title.Length > prefix.Length ? title[prefix.Length..] : title;
    }

    /// <summary>
    ///     Start, short: the time alone ("09:14:21") for a task of the day, otherwise the day and time ("04/10 23:40"); day taken in the
    ///     <paramref name="zone" /> time zone.
    /// </summary>
    public static string Start(DateTimeOffset started, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(started, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return local.ToString(local.Date == today ? "HH:mm:ss" : "dd/MM HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Duration, up to <paramref name="now" /> for a running task ("38 s", "3 min 33 s", "2 h 07 min").</summary>
    public static string Duration(TaskDto task, DateTimeOffset now) => JobRules.Elapsed(task.StartedAt, task.IsFinished ? task.EndedAt ?? task.StartedAt : null, now);

    /// <summary>
    ///     Known duration: running, or finished with its end; a finished wilco action whose end was not carried over displays no duration
    ///     rather than a false "0 s".
    /// </summary>
    public static bool HasDuration(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return !task.IsFinished || task.EndedAt is not null;
    }

    /// <summary>Duration in seconds (sorting); a running task counts up to <paramref name="now" />.</summary>
    public static double Seconds(TaskDto task, DateTimeOffset now) =>
        Math.Max(0, ((task.IsFinished ? task.EndedAt ?? task.StartedAt : now) - task.StartedAt).TotalSeconds);

    /// <summary>
    ///     Short duration (task banner, tasks of a VM): "38 s", "3 min", "2 h 7 min". A finished task stops at its end (at
    ///     zero without a known end date): it no longer counts up to <paramref name="now" />.
    /// </summary>
    public static string ShortDuration(TaskDto task, DateTimeOffset now)
    {
        var seconds = (long)Seconds(task, now);
        return seconds < 60 ? string.Create(CultureInfo.InvariantCulture, $"{seconds} s") : DisplayFormat.Uptime(seconds);
    }

    /// <summary>
    ///     Row read from Proxmox completed by the application's tracking (author, label, job), and by its end when the tracking has seen it (status
    ///     read on the node) while the cluster list still gives it as running: /cluster/tasks is only rebroadcast by each node with a
    ///     delay (frozen if its pvestatd hangs), and the duration kept rising endlessly.
    /// </summary>
    public static TaskDto Merge(TaskDto fromProxmox, TaskDto tracked)
    {
        ArgumentNullException.ThrowIfNull(fromProxmox);
        ArgumentNullException.ThrowIfNull(tracked);
        var merged = fromProxmox with { RequestedBy = tracked.RequestedBy, RequestedById = tracked.RequestedById, Description = tracked.Description, JobId = tracked.JobId, JobTitle = tracked.JobTitle,
            OperationNumber = tracked.OperationNumber ?? fromProxmox.OperationNumber, TargetName = tracked.TargetName ?? fromProxmox.TargetName };
        return fromProxmox.IsFinished || !tracked.IsFinished
            ? merged
            : merged with { State = tracked.State, ExitStatus = tracked.ExitStatus, EndedAt = tracked.EndedAt };
    }

    /// <summary>A task no longer followed, completed by the audit entry that launched it; the label only for a power action, which the entry says in full.</summary>
    public static TaskDto Launched(TaskDto task, AuditEntryDto launch)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(launch);
        var name = string.IsNullOrEmpty(launch.EntityName) ? null : launch.EntityName;
        PowerAction? power = Enum.GetValues<PowerAction>().Where(a => AuditActions.FromPower(a) == launch.Action).Select(a => (PowerAction?)a).FirstOrDefault();
        return task with
        {
            RequestedBy = launch.UserEmail, RequestedById = launch.UserId, OperationNumber = task.OperationNumber ?? launch.OperationNumber,
            TargetName = task.TargetName ?? name,
            Description = task.Description ?? (power is { } action && name is not null ? string.Format(CultureInfo.CurrentCulture, Messages.Task_Power, ActionWords.Of(action), name) : null)
        };
    }

    /// <summary>
    ///     A clean reboot launched here ends when the VM stops, then its node starts it again under "root@pam": that start belongs to the person who
    ///     asked for the reboot. Only the one of the same VM, on the same node, within the second of that end; any other stays "outside the application".
    /// </summary>
    public static IReadOnlyList<TaskDto> WithRebootStarts(IReadOnlyList<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var reboots = tasks.Where(t => t is { Type: "qmreboot", RequestedBy: not null, EndedAt: not null }).ToList();
        return reboots.Count == 0 ? tasks
            : [.. tasks.Select(t => t is { Type: "qmstart", RequestedBy: null, ProxmoxUser: "root@pam" } && reboots.FirstOrDefault(r => Restarts(r, t)) is { } reboot
                ? t with { RequestedBy = reboot.RequestedBy, RequestedById = reboot.RequestedById, OperationNumber = reboot.OperationNumber }
                : t)];

        static bool Restarts(TaskDto reboot, TaskDto start) =>
            reboot.DatacenterId == start.DatacenterId && reboot.Node == start.Node && reboot.TargetId == start.TargetId
            && start.StartedAt >= reboot.EndedAt && start.StartedAt <= reboot.EndedAt + TimeSpan.FromSeconds(1);
    }

    /// <summary>Message of a task in error or with warnings (the Proxmox output), null for an OK or running task.</summary>
    public static string? Problem(TaskDto task) =>
        task.State is TaskState.Error or TaskState.Warning && !string.IsNullOrWhiteSpace(task.ExitStatus)
                                                           && !string.Equals(task.ExitStatus.Trim(), "OK", StringComparison.OrdinalIgnoreCase)
            ? task.ExitStatus.Trim()
            : null;

    /// <summary>
    ///     Cause of a failure read in the task log, when the end status is generic ("job errors"): the last
    ///     "ERROR:" line (or a non-generic "TASK ERROR:"), without its prefix, reduced to its last part after " - " ("backup owner
    ///     check failed (…)"); null if the log says nothing about it.
    /// </summary>
    public static string? Cause(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string? found = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var text = line.StartsWith("TASK ERROR:", StringComparison.Ordinal) ? line["TASK ERROR:".Length..]
                : line.StartsWith("ERROR:", StringComparison.Ordinal) ? line["ERROR:".Length..]
                : null;
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Equals("job errors", StringComparison.OrdinalIgnoreCase))
                continue;
            found = text;
        }

        if (found is null)
            return null;
        var last = found.LastIndexOf(" - ", StringComparison.Ordinal);
        return last >= 0 && last + 3 < found.Length ? found[(last + 3)..].Trim() : found;
    }

    /// <summary>
    ///     Short cause, in French, of the end status of a failed task: the common Proxmox errors are said in
    ///     plain words (locked disk, no space left, timeout…), the others stay as is, reduced to 80 characters; null for an
    ///     empty or generic status ("job errors"), whose cause is in the log.
    /// </summary>
    public static string? ShortCause(string? status)
    {
        var text = status?.Trim();
        if (string.IsNullOrEmpty(text) || text.Equals("OK", StringComparison.OrdinalIgnoreCase) || text.Equals("job errors", StringComparison.OrdinalIgnoreCase))
            return null;
        return KnownCause(text) ?? (TextRules.CutAtWord(text, _CauseLength));
    }

    /// <summary>The French text of a common Proxmox error (<c>_KnownCauses</c> table), null for an unknown text.</summary>
    public static string? KnownCause(string? status)
    {
        var text = status?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        foreach (var (needle, french) in _KnownCauses)
        {
            if (ContainsCause(text, needle))
                return Entities.Localization.Text.T(french);
        }

        return null;
    }

    private const int _CauseLength = 80;

    /// <summary>"lock" is only read alone or at the start of a word: "clock skew" or "block device" are not a lock.</summary>
    private static bool ContainsCause(string text, string needle)
    {
        for (var at = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(needle, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (needle != "lock" || at == 0 || !char.IsLetter(text[at - 1]))
                return true;
        }

        return false;
    }

    private static readonly (string Needle, string French)[] _KnownCauses =
    [
        ("quit/powerdown failed", "arrêt propre refusé par la VM"),
        ("lock", "disque ou VM verrouillé"),
        ("no space left", "plus de place sur le stockage"),
        ("not enough space", "plus de place sur le stockage"),
        ("disk quota", "plus de place sur le stockage"),
        ("timeout", "délai dépassé"),
        ("timed out", "délai dépassé"),
        ("connection refused", "serveur injoignable"),
        ("no route to host", "serveur injoignable"),
        ("permission denied", "droits refusés"),
        ("authentication failure", "droits refusés"),
        ("guest agent", "agent invité absent"),
        ("interrupted by signal", "tâche interrompue"),
        ("aborted", "tâche interrompue"),
        ("owner check failed", "propriétaire de la sauvegarde différent"),
        // After "guest agent": "guest agent is not running" stays "guest agent missing".
        ("not running", "VM déjà arrêtée"),
        ("already running", "VM déjà démarrée"),
        ("unable to find configuration file", "VM introuvable"),
        ("does not exist", "introuvable")
    ];

    /// <summary>
    ///     Tasks running longer than usual (pure core): their duration reaches <paramref name="percent" /> % of the median of the
    ///     durations of the finished OK tasks of the same type on the same target (datacenter, type, target or node); at least
    ///     <paramref name="minSamples" /> reference tasks (<c>taches.longue.references</c> setting), otherwise nothing is said. Returns the UPIDs.
    /// </summary>
    public static HashSet<string> Longer(IEnumerable<TaskDto> tasks, DateTimeOffset now, int percent, int minSamples = 3)
    {
        var all = tasks.ToList();
        var history = all.Where(t => t is { State: TaskState.Ok, IsFinished: true } && t.EndedAt is not null)
            .ToLookup(Key, t => t.EndedAt!.Value - t.StartedAt);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in all.Where(t => t.State == TaskState.Running))
        {
            var durations = history[Key(task)].Where(d => d > TimeSpan.Zero).Order().ToList();
            if (durations.Count < Math.Max(1, minSamples))
                continue;
            var median = durations.Count % 2 == 1 ? durations[durations.Count / 2] : (durations[durations.Count / 2 - 1] + durations[durations.Count / 2]) / 2;
            if (now - task.StartedAt > median * (Math.Max(100, percent) / 100.0))
                result.Add(task.Upid);
        }

        return result;
    }

    private static (string, string, string) Key(TaskDto task) => (task.DatacenterId, task.Type, task.TargetId ?? task.Node);

    /// <summary>Tasks by state.</summary>
    public static TaskCounts Count(IEnumerable<TaskDto> tasks)
    {
        int running = 0, ok = 0, warning = 0, error = 0;
        foreach (var task in tasks)
        {
            switch (task.State)
            {
                case TaskState.Running: running++; break;
                case TaskState.Ok: ok++; break;
                case TaskState.Warning: warning++; break;
                default: error++; break;
            }
        }

        return new TaskCounts(running, ok, warning, error);
    }

    /// <summary>
    ///     Tasks kept for the list: all the running ones, then the <paramref name="max" /> most recent finished ones;
    ///     from most recent to oldest. A running task launched early no longer drops off the list when the recent ones fill it.
    /// </summary>
    public static IReadOnlyList<TaskDto> Keep(IEnumerable<TaskDto> tasks, int max)
    {
        var all = tasks.ToList();
        return all.Where(t => t.State == TaskState.Running)
            .Concat(all.Where(t => t.State != TaskState.Running).OrderByDescending(t => t.StartedAt).Take(Math.Max(0, max)))
            .OrderByDescending(t => t.StartedAt)
            .ToList();
    }
}
