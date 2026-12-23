namespace Entities.Models;

/// <summary>
///     An operation viewed by its number ("/operations/26A-42" page): its audit entries visible to the caller, oldest
///     first (arming, launch, Proxmox task, outcome), and the job that carried it out if there is one (batch: a single number, its steps).
/// </summary>
public sealed record OperationDto
{
    /// <summary>Full number ("11131.26A-42"), as stored.</summary>
    public string Number { get; init; } = "";

    public IReadOnlyList<AuditEntryDto> Entries { get; init; } = [];

    public JobDto? Job { get; init; }

    /// <summary>More audit entries than the page reads: the oldest ones are missing.</summary>
    public bool Truncated { get; init; }
}
