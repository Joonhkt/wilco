using Entities.Localization;

namespace Entities.Models;

/// <summary>Proxmox task (UPID), started from the application or read from /cluster/tasks.</summary>
public sealed record TaskDto
{
    public required string Upid { get; init; }

    /// <summary>UPID to show when it differs from the <see cref="Upid" /> key (node hidden, Proxmox account removed); null otherwise.</summary>
    public string? UpidText { get; init; }
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string Node { get; init; }

    /// <summary>
    ///     PVE datacenter or PBS server: stopping a PBS task requires "Operate the PBS servers", and the arming offered is that of the
    ///     PBS server.
    /// </summary>
    public EndpointKind EndpointKind { get; init; } = EndpointKind.Pve;

    /// <summary>Type Proxmox : qmstart, qmigrate, vzdump, qmsnapshot...</summary>
    public string Type { get; init; } = "";

    /// <summary>Target identifier (often the VMID).</summary>
    public string? TargetId { get; init; }

    /// <summary>Name of the target VM ("web-demo1"), read from the inventory; null if the target is not a known VM.</summary>
    public string? TargetName { get; init; }

    /// <summary>Proxmox user who started the task (the application's token, or a human).</summary>
    public string ProxmoxUser { get; init; } = "";

    /// <summary>
    ///     Started by the application's token (<see cref="ProxmoxUser" /> = this token: console, task no longer tracked): never "started outside
    ///     the application", even without a known requester.
    /// </summary>
    public bool ByApplication { get; init; }

    /// <summary>Utilisateur de l'application a l'origine de l'operation (taches lancees ici).</summary>
    public string? RequestedBy { get; init; }

    /// <summary>Identifier of this person: they follow their task in real time, even if they only see a pool or a VM.</summary>
    public string? RequestedById { get; init; }

    /// <summary>
    ///     Readable label ("Start web-01"), for tasks started here; written in the language of the person who started it, read in that of the
    ///     viewer (no "Déplacement du disque…" in the English interface), like the title of a job.
    /// </summary>
    public string? Description { get => InLanguage(field); init; }

    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public TaskState State { get; init; } = TaskState.Running;

    /// <summary>OK, WARNINGS: n, or the error message.</summary>
    public string? ExitStatus { get; init; }

    /// <summary>Job the task is a step of ("View the operation" link), null for a standalone task.</summary>
    public string? JobId { get; init; }

    /// <summary>Title of that job.</summary>
    public string? JobTitle { get => InLanguage(field); init; }

    private static string? InLanguage(string? text) => ResourceTexts.InViewerLanguage(text);

    /// <summary>
    ///     Bulk action without a job (shut down 12 VMs, bulk HA) the task is part of: in-memory identifier, set when tracking starts (no table or
    ///     migration). Tasks with the same identifier fit on a single row and raise only one alert, at the end (<c>PopRules</c>).
    /// </summary>
    public string? BulkId { get; init; }

    /// <summary>Title of the bulk action ("Shut down 12 VMs").</summary>
    public string? BulkTitle { get; init; }

    /// <summary>Number of VMs targeted by the bulk action at launch.</summary>
    public int BulkSize { get; init; }

    /// <summary>The bulk action is still starting its tasks: its row stays in progress even if the tasks already started are finished.</summary>
    public bool BulkOpen { get; init; }

    /// <summary>Number of the operation that started the task ("11131.26A-42"), null for a task started outside wilco.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>
    ///     Outcome lost with the node (node silent beyond the maximum wait, task not found, task cut off by the node shutting down): the job
    ///     it is a step of offers "Retry the task".
    /// </summary>
    public bool Lost { get; init; }

    /// <summary>Progress of a local task (package update): items done; null as long as nothing is announced.</summary>
    public int? ProgressDone { get; init; }

    /// <summary>Announced total of this progress (packages to update); null until the tool has given it.</summary>
    public int? ProgressTotal { get; init; }

    public bool IsFinished => State != TaskState.Running;

    /// <summary>
    ///     Bar of a step without a Proxmox task (package update inside the VM): local identifier, never sent to Proxmox, without a Proxmox
    ///     log.
    /// </summary>
    public bool IsLocal => Upid.StartsWith(LocalPrefix, StringComparison.Ordinal);

    public const string LocalPrefix = "LOCAL:";
}

/// <summary>Log of a task.</summary>
public sealed record TaskLogDto
{
    public IReadOnlyList<string> Lines { get; init; } = [];
    public TaskState State { get; init; }
    public string? ExitStatus { get; init; }
}

/// <summary>
///     Marker of a slice of tasks ("Show older tasks"): the finished tasks older than this one, by start then by
///     UPID (several tasks start within the same second).
/// </summary>
public sealed record TaskCursor(long Before, string Upid);

/// <summary>A slice of tasks: those in progress (first slice only) then the finished ones, and the marker of the next one.</summary>
public sealed record TaskPageDto
{
    public IReadOnlyList<TaskDto> Tasks { get; init; } = [];

    /// <summary>Marker of the older slice; null: nothing older.</summary>
    public TaskCursor? Older { get; init; }
}
