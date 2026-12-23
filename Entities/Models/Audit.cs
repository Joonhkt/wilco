using Entities.Localization;

namespace Entities.Models;

/// <summary>Audit log entry.</summary>
public sealed record AuditEntryDto
{
    public long Id { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public string UserId { get; init; } = "";
    public string UserEmail { get; init; } = "";
    public string Action { get; init; } = "";
    public string EntityType { get; init; } = "";
    public string EntityId { get; init; } = "";
    public string? EntityName { get; init; }
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }

    /// <summary>
    ///     Detail read in the person's language when the entry carries its parts (<see cref="DetailParts" />), otherwise the written text
    ///     (older entry).
    /// </summary>
    public string? Details { get => AuditDetail.Display(field, DetailParts); init; }

    /// <summary>Detail in neutral form (JSON: Messages key and values); null for an older entry.</summary>
    public string? DetailParts { get; init; }

    public bool Success { get; init; }
    public long DurationMs { get; init; }
    public string? IpAddress { get; init; }
    public string? CorrelationId { get; init; }

    /// <summary>UPID of the Proxmox task started, if there is one.</summary>
    public string? Upid { get; init; }

    /// <summary>Outcome of the Proxmox task: Running, OK, or the error message.</summary>
    public string? TaskStatus { get; init; }

    /// <summary>
    ///     Time when the task outcome was reported (last report, audit_issues_taches): the real end of a tracked action (package
    ///     update), for which <see cref="DurationMs" /> only measures the launch; null without a reported outcome or when the read does not give it.
    /// </summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Operation number ("11131.26A-42", docs/numeros.md), null for an entry older than operation numbers.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Origin of the action (<see cref="AuditOrigins" />); null for an entry older than this field (counted as the screen).</summary>
    public string? Origin { get; init; }
}

/// <summary>Search filters for the audit log.</summary>
public sealed record AuditQuery
{
    /// <summary>
    ///     Search in the user, the entity and the datacenter; a text that starts with "UPID:" searches for the Proxmox task, an
    ///     operation number ("26A-42" or full) searches for that operation.
    /// </summary>
    public string? Search { get; init; }

    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }

    /// <summary>A module (see <see cref="AuditModules" />): its actions. Ignored when actions are given. Several: <see cref="Modules" />.</summary>
    public string? Module { get; init; }

    /// <summary>An action. Several: <see cref="Actions" />.</summary>
    public string? Action { get; init; }

    /// <summary>An entity type. Several: <see cref="EntityTypes" />.</summary>
    public string? EntityType { get; init; }

    /// <summary>Modules (repeated parameter: modules=Snapshots&amp;modules=Sécurité): the actions of any of them. Ignored when actions are given.</summary>
    public IReadOnlyList<string>? Modules { get; init; }

    /// <summary>Actions (repeated parameter): any of them, in addition to <see cref="Action" />.</summary>
    public IReadOnlyList<string>? Actions { get; init; }

    /// <summary>Entity types (repeated parameter): any of them, in addition to <see cref="EntityType" />.</summary>
    public IReadOnlyList<string>? EntityTypes { get; init; }

    /// <summary>A datacenter or PBS server (identifier). Several: <see cref="DatacenterIds" />.</summary>
    public string? DatacenterId { get; init; }

    /// <summary>Datacenters or PBS servers (repeated parameter: datacenterIds=…): any of them, in addition to <see cref="DatacenterId" />.</summary>
    public IReadOnlyList<string>? DatacenterIds { get; init; }

    /// <summary>
    ///     Datacenters whose log the person can read: null = all; otherwise only the entries of these datacenters pass, never those
    ///     without a datacenter (or of a PBS server). Set by the API from the rights, never read from the address.
    /// </summary>
    public IReadOnlyList<string>? AllowedDatacenters { get; init; }

    /// <summary>Exact correlation ID (X-Correlation-ID): the whole chain of an action, job included.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>User: e-mail or identifier, contains (case-insensitive).</summary>
    public string? User { get; init; }

    /// <summary>
    ///     Roles granted or removed (repeated parameter: roles=Bloque&amp;roles=…, role identifiers): the "Right granted" and
    ///     "Right removed" entries of any of them (faster than a search in the detail).
    /// </summary>
    public IReadOnlyList<string>? Roles { get; init; }

    /// <summary>Saved names of the <see cref="Roles" />, in the same order: filled in by the API (the log detail carries the name), never read from the address.</summary>
    public IReadOnlyList<string>? RoleNames { get; init; }

    /// <summary>"Failures only": keeps only failed or refused entries; the CSV export follows the same filter.</summary>
    public bool FailuresOnly { get; init; }

    /// <summary>Origins (repeated parameter: origins=token&amp;origins=mcp, <see cref="AuditOrigins" />): any of them; "ui" also counts older entries.</summary>
    public IReadOnlyList<string>? Origins { get; init; }

    /// <summary>"Hide sign-ins": leaves local sign-ins out of the log.</summary>
    public bool HideLogins { get; init; }

    /// <summary>Exact target (EntityId): the history of a single setting (setting key); null: no filter.</summary>
    public string? EntityId { get; init; }

    /// <summary>Cursor: identifier of the last entry of the previous page.</summary>
    public long? Before { get; init; }

    public int PageSize { get; init; } = 100;
}

/// <summary>
///     Datacenter or PBS server present in the audit log: choice of the Datacenter filter, readable with read access to the audit alone
///     (identifier and last logged name, nothing else; a datacenter deleted since then remains there).
/// </summary>
public sealed record AuditDatacenterDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
}

/// <summary>Page of the audit log.</summary>
public sealed record AuditPage
{
    public IReadOnlyList<AuditEntryDto> Items { get; init; } = [];

    /// <summary>To be passed back in <see cref="AuditQuery.Before" />; null if there is nothing left.</summary>
    public long? NextCursor { get; init; }

    public bool HasMore => NextCursor.HasValue;

    /// <summary>
    ///     Entries that pass the filters, counted on the first page only (null on the following ones) and up to the "Audit log: entries
    ///     counted at most" setting: see <see cref="TotalCapped" />.
    /// </summary>
    public long? Total { get; init; }

    /// <summary>More entries than the count cap: <see cref="Total" /> is that cap ("10,000+").</summary>
    public bool TotalCapped { get; init; }
}

/// <summary>CSV export of the log: the file, and the cap reached (null: all filtered entries are in it).</summary>
public sealed record AuditExportDto
{
    public byte[] Content { get; init; } = [];

    /// <summary>"Audit log: entries exported at most" cap reached: only the most recent ones are in the file.</summary>
    public int? TruncatedAt { get; init; }
}

/// <summary>
///     Audit log summary for the Administration page: entries of the last days, recent denied accesses (who, where), latest
///     administration changes (settings, integrations, datacenters and PBS, rights). Periods and number of changes: "Administration: …"
///     settings of the Security group.
/// </summary>
public sealed record AuditSummaryDto
{
    /// <summary>Period counted by <see cref="Entries" />, in days.</summary>
    public int Days { get; init; }

    /// <summary>Log entries over the last <see cref="Days" /> days.</summary>
    public long Entries { get; init; }

    /// <summary>Period of the denied accesses, in hours.</summary>
    public int Hours { get; init; }

    /// <summary>Accesses denied over the last <see cref="Hours" /> hours.</summary>
    public int AccessDenied { get; init; }

    /// <summary>People denied (e-mail or identifier), from most recent to oldest, without duplicates.</summary>
    public IReadOnlyList<string> DeniedUsers { get; init; } = [];

    /// <summary>Datacenters of the denials (name), without duplicates.</summary>
    public IReadOnlyList<string> DeniedDatacenters { get; init; } = [];

    /// <summary>Latest successful administration changes, most recent first.</summary>
    public IReadOnlyList<AuditEntryDto> Changes { get; init; } = [];
}
