using Entities.Models;

namespace Wilco.Api.Data;

/// <summary>
///     Access point as stored, secret decrypted: a Proxmox VE datacenter or a Proxmox Backup Server
///     (same shape, distinct tables, see <see cref="Kind" />). Never leaves the API:
///     the front end receives a <see cref="DatacenterDto" /> without the secret.
/// </summary>
public sealed record DatacenterRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Set by the repository according to the table read: never typed in.</summary>
    public EndpointKind Kind { get; init; } = EndpointKind.Pve;

    /// <summary>Number given on addition by the repository (1, 2, 3… within its kind), never reused; 0 as long as it is not saved.</summary>
    public int Number { get; init; }

    public string Description { get; init; } = "";
    public required string ApiUrl { get; init; }
    public required string TokenId { get; init; }

    /// <summary>Secret in clear text (encrypted at rest by the repository).</summary>
    public required string TokenSecret { get; init; }

    public bool VerifyTls { get; init; } = true;
    public string? TlsFingerprint { get; init; }

    /// <summary>Fallback URLs (other entry nodes), tried in order when the main one does not answer.</summary>
    public IReadOnlyList<string> FallbackUrls { get; init; } = [];

    /// <summary>Pinned CA (normalised PEM): takes precedence over the fingerprint and VerifyTls.</summary>
    public string? TlsCaCertificate { get; init; }

    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>Default backup (PVE datacenter): storage, mode, compression, all optional.</summary>
    public BackupDefaultsDto BackupDefaults { get; init; } = new();

    /// <summary>Own RAM thresholds (PVE datacenter): Health and placements; empty: those of Settings.</summary>
    public HealthThresholdsDto HealthThresholds { get; init; } = new();

    /// <summary>Colour chosen with a click on its badge (one of <c>DatacenterColors.Palette</c>); null: that of its number.</summary>
    public string? Color { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string CreatedBy { get; init; } = "";

    public DatacenterRef ToRef() => new(Id, Name, Protection);

    /// <summary>Secrets are never displayed, not even in the logs.</summary>
    public override string ToString() => $"Datacenter {Name} ({ApiUrl})";
}
