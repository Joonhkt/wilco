using System.Text.Json.Serialization;

namespace Entities.Models;

[JsonConverter(typeof(JsonStringEnumConverter<HealthSeverity>))]
public enum HealthSeverity
{
    Info,
    Warning,
    Critical
}

/// <summary>Item to deal with (Health page): named, located, clickable.</summary>
public sealed record HealthFindingDto
{
    public HealthSeverity Severity { get; init; }

    /// <summary>Family: Datacenter, Node, Storage, Disks, Replication, HA, Tasks, Backups, Ceph, Certificates, PBS, Capacity, Optimizations.</summary>
    public required string Category { get; init; }

    public required string Title { get; init; }
    public string? Detail { get; init; }
    public string? DatacenterName { get; init; }

    /// <summary>Page of the application where it can be dealt with.</summary>
    public string? Link { get; init; }

    /// <summary>Affected items (VMs, nodes, tasks), each leading to its page.</summary>
    public IReadOnlyList<HealthItemDto> Items { get; init; } = [];

    /// <summary>Inventory filtered on the affected VMs, all selected (bulk actions), null if there is no VM.</summary>
    public string? InventoryLink { get; init; }

    /// <summary>
    ///     Check that produced the finding (stable identifier: "node-ram", "storage-full", "ceph.pg_degraded"…), independent of the
    ///     displayed text; null for a finding stored in the database before this field was added (it cannot be ignored).
    /// </summary>
    public string? Check { get; init; }

    /// <summary>Object concerned within the block (node, storage, VM, disk…), null when the finding applies to the whole block.</summary>
    public string? Subject { get; init; }

    /// <summary>
    ///     Measurement that triggered the finding, when the check has one (promised RAM: 1.26 for 126%): the datacenter page reuses it
    ///     as is, without recomputing it (a single figure for the same node); null otherwise, or for a finding stored earlier.
    /// </summary>
    public double? Value { get; init; }

    /// <summary>
    ///     Stable key of the alert: block + check + object (<c>HealthAlertRules.Key</c>), the same from one check run to the next whatever
    ///     the figures in the title. Used by the "Ignore" decisions; null without <see cref="Check" />.
    /// </summary>
    public string? Key { get; init; }

    /// <summary>Client of the VM concerned (badge leading to its page); null for a finding that does not target a client's VM.</summary>
    public string? ClientCode { get; init; }

    /// <summary>Company name of the client of the VM concerned.</summary>
    public string? ClientName { get; init; }

    /// <summary>
    ///     Texts of the finding in languages other than French ("en" → texts), written along with it from the same readings
    ///     (<c>HealthTexts</c>); reading returns the finding in the person's language, without this field. Null: finding stored in the database earlier.
    /// </summary>
    public IReadOnlyDictionary<string, HealthFindingTexts>? Texts { get; init; }

    /// <summary>"Unreachable" finding: time of the first check that saw it (kept as long as it stays so); null otherwise.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>
    ///     Finding kept from an earlier check because its datacenter or PBS is unreachable: time of its data ("data from"),
    ///     its actions suspended; null for a finding read by this check.
    /// </summary>
    public DateTimeOffset? DataAt { get; init; }
}

/// <summary>Texts of a health finding in one language: family, title, detail, and the label and details of each item (same order).</summary>
public sealed record HealthFindingTexts
{
    public required string Category { get; init; }
    public required string Title { get; init; }
    public string? Detail { get; init; }
    public IReadOnlyList<HealthItemTexts> Items { get; init; } = [];
}

/// <summary>Label and details of an item in one language.</summary>
public sealed record HealthItemTexts(string Label, string? Note);

/// <summary>Item affected by a health finding.</summary>
public sealed record HealthItemDto
{
    public required string Label { get; init; }
    public string? Link { get; init; }

    /// <summary>Details (error message of a task, date of the last backup...), in a tooltip.</summary>
    public string? Note { get; init; }

    /// <summary>Details shown on the badge itself (short cause and date of a failed task); null: nothing.</summary>
    public string? Detail { get; init; }

    /// <summary>Client of the item's VM (finding with several clients: one badge per VM); null otherwise.</summary>
    public string? ClientCode { get; init; }

    /// <summary>Number of the wilco operation behind the item (failed task started by wilco): "Open the operation" link; null otherwise.</summary>
    public string? OperationNumber { get; init; }

    public string? ClientName { get; init; }

    /// <summary>VM already covered by an active scheduled backup (backup finding); null: unknown or not applicable.</summary>
    public bool? InJob { get; init; }
}

/// <summary>
///     Last result of the checks (computed at startup, every N hours or on demand, never on read), limited to the
///     blocks the person may see. <see cref="Findings" /> and <see cref="Skipped" /> flatten the blocks.
/// </summary>
public sealed record HealthReportDto
{
    /// <summary>End of the last complete run (default value before the very first one).</summary>
    public DateTimeOffset CheckedAt { get; init; }

    public IReadOnlyList<HealthFindingDto> Findings { get; init; } = [];

    /// <summary>Checks that could not be done (datacenter unreachable, rights).</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];

    /// <summary>One block per datacenter and PBS server checked, each with its own date.</summary>
    public IReadOnlyList<HealthSectionDto> Sections { get; init; } = [];

    /// <summary>Datacenters and PBS servers not checked yet (added since the last run).</summary>
    public IReadOnlyList<HealthTargetDto> NotChecked { get; init; } = [];

    /// <summary>Current run, last complete run and next automatic run.</summary>
    public HealthStatusDto Status { get; init; } = new();

    /// <summary>
    ///     Active "Ignore" decisions that the person can see, each with the findings it currently removes from the counters (collapsed
    ///     "Ignored" section of the page): these findings are neither in <see cref="Findings" /> nor in the blocks.
    /// </summary>
    public IReadOnlyList<HealthIgnoredDto> Ignored { get; init; } = [];
}
