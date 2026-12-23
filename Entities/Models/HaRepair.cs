namespace Entities.Models;

/// <summary>
///     Options of an HA resource, read again just before its removal (GET /cluster/ha/resources), to put it back exactly as it was
///     (repair of a service in error, leaving HA for the duration of a migration).
/// </summary>
public sealed record HaResourceOptions
{
    public required string Sid { get; init; }

    /// <summary>Requested state (started, stopped…); null: not read, Proxmox uses started.</summary>
    public string? State { get; init; }

    public string? Group { get; init; }
    public int? MaxRestart { get; init; }
    public int? MaxRelocate { get; init; }
    public string? Comment { get; init; }

    /// <summary>PVE 9: return to the preferred node (0/1); null: not set.</summary>
    public int? Failback { get; init; }
}
