namespace Entities.Models;

/// <summary>
///     Datacenter (Proxmox VE cluster or standalone node) as seen by the front end.
///     The token secret never leaves it: only <see cref="HasTokenSecret" /> tells whether it is present.
/// </summary>
public sealed record DatacenterDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";

    /// <summary>Number given when added (1, 2, 3…), never reused: it is part of the operation number (docs/numeros.md).</summary>
    public int Number { get; init; }

    /// <summary>Proxmox VE (datacenter) or Proxmox Backup Server: same configuration, same protection.</summary>
    public EndpointKind Kind { get; init; } = EndpointKind.Pve;

    /// <summary>API URL, e.g. https://pve1.example.local:8006 (PBS: port 8007).</summary>
    public required string ApiUrl { get; init; }

    /// <summary>API token identifier, e.g. wilco@pve!wilco.</summary>
    public required string TokenId { get; init; }

    public bool HasTokenSecret { get; init; }

    /// <summary>False: saved with "do not verify" before 1.0.0-beta.4, its certificate is still verified and has to be accepted (fingerprint or CA).</summary>
    public bool VerifyTls { get; init; } = true;

    /// <summary>Pinned SHA-256 fingerprint of the certificate (Proxmox self-signed certificate). Takes precedence over VerifyTls.</summary>
    public string? TlsFingerprint { get; init; }

    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>Colour shown (scheduler, tabs): the chosen one, otherwise the one of its number (<c>DatacenterColors.Of</c>).</summary>
    public string Color { get; init; } = "";

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string CreatedBy { get; init; } = "";

    /// <summary>Arming state for the user making the request.</summary>
    public ArmingStatusDto Arming { get; init; } = new();

    /// <summary>Fallback URLs (other entry nodes), tried in order when the main URL does not respond (0 to 4).</summary>
    public IReadOnlyList<string> FallbackUrls { get; init; } = [];

    /// <summary>
    ///     Pinned CA in PEM format (cluster CA: /etc/pve/pve-root-ca.pem). When set, it takes precedence over the fingerprint and over
    ///     VerifyTls: any certificate it signed is accepted (any node, renewed certificate). Public, not a secret.
    /// </summary>
    public string? TlsCaCertificate { get; init; }

    /// <summary>Added without its automatic tasks: wilco does nothing there by itself until a person allows them.</summary>
    public bool AutomaticWaiting { get; init; }

    /// <summary>Entry nodes as seen by the API (active URL, URLs down), in order: main then fallbacks. Empty if unknown.</summary>
    public IReadOnlyList<EntryPointStatusDto> EntryPoints { get; init; } = [];

    /// <summary>URL currently serving the requests: a fallback URL if the main one is down.</summary>
    public string ActiveUrl => EntryPoints.FirstOrDefault(e => e.Active)?.Url ?? ApiUrl;

    /// <summary>Default backup (PVE datacenter): preselected storage, mode, compression.</summary>
    public BackupDefaultsDto BackupDefaults { get; init; } = new();

    /// <summary>RAM thresholds specific to the datacenter (Health and placements); empty: those of the Settings.</summary>
    public HealthThresholdsDto HealthThresholds { get; init; } = new();
}

/// <summary>Arming state of a datacenter for the current user.</summary>
public sealed record ArmingStatusDto
{
    public bool IsArmed { get; init; }

    /// <summary>True for a test datacenter: armed by default, nothing to do.</summary>
    public bool ArmedByDefault { get; init; }

    /// <summary>End of the arming (armed production datacenter).</summary>
    public DateTimeOffset? ArmedUntil { get; init; }

    /// <summary>True if this datacenter is armed with a passkey (production, "Production arming by passkey"): a code does not arm it.</summary>
    public bool Passkey { get; init; }
}

/// <summary>Creation or change of a datacenter.</summary>
public sealed record DatacenterUpsertRequest
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string ApiUrl { get; init; } = "";
    public string TokenId { get; init; } = "";

    /// <summary>Token secret. Empty when changing = keep the saved secret.</summary>
    public string? TokenSecret { get; init; }

    public bool VerifyTls { get; init; } = true;
    public string? TlsFingerprint { get; init; }
    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;

    /// <summary>Fallback URLs, in the order they are tried (0 to 4, same protocol as the main URL).</summary>
    public IReadOnlyList<string> FallbackUrls { get; init; } = [];

    /// <summary>Pinned CA (PEM): when set, it replaces the fingerprint and the standard verification.</summary>
    public string? TlsCaCertificate { get; init; }

    /// <summary>Default backup (PVE datacenter). Null: unchanged when changing, none when creating.</summary>
    public BackupDefaultsDto? BackupDefaults { get; init; }

    /// <summary>Own RAM thresholds (PVE datacenter). Null: unchanged when changing, those of the Settings when creating.</summary>
    public HealthThresholdsDto? HealthThresholds { get; init; }

    /// <summary>Production armed by passkey: signature of "no longer in production" for this datacenter; null for any other change.</summary>
    public PasskeyResponseRequest? Signature { get; init; }

    /// <summary>New PVE datacenter where another {app} is active, without a production to arm: the code of the refusal, copied.</summary>
    public string? ConfirmName { get; init; }

    /// <summary>New PBS: the module that keeps it, see <see cref="PlaceOfferDto" />.</summary>
    public string? Module { get; init; }

    /// <summary>The token secret is never shown, not even in a log: only whether it is present.</summary>
    public override string ToString() =>
        $"{nameof(DatacenterUpsertRequest)} {{ Name = {Name}, ApiUrl = {ApiUrl}, TokenId = {TokenId}, TokenSecret = {(string.IsNullOrEmpty(TokenSecret) ? "(vide)" : "***")} }}";
}

/// <summary>Connection test of a configuration, saved or not.</summary>
public sealed record ConnectionTestRequest
{
    /// <summary>Existing datacenter: its secret is reused if <see cref="Settings" />.TokenSecret is empty.</summary>
    public string? DatacenterId { get; init; }

    public DatacenterUpsertRequest Settings { get; init; } = new();

    /// <summary>Without the token secret (<see cref="DatacenterUpsertRequest.ToString" />).</summary>
    public override string ToString() => $"{nameof(ConnectionTestRequest)} {{ DatacenterId = {DatacenterId}, Settings = {Settings} }}";
}

/// <summary>Result of a connection test to the Proxmox API.</summary>
public sealed record ConnectionTestResult
{
    public bool Success { get; init; }

    /// <summary>Proxmox VE version (e.g. 9.0.3).</summary>
    public string? Version { get; init; }

    public string? ClusterName { get; init; }
    public int NodeCount { get; init; }
    public bool? Quorate { get; init; }
    public string? ErrorMessage { get; init; }
    public string? TechnicalDetails { get; init; }

    /// <summary>SHA-256 fingerprint of the certificate presented by the server, to pin it knowingly.</summary>
    public string? ObservedFingerprint { get; init; }

    /// <summary>
    ///     Presented certificate trusted by the container's authorities, host name included (Let's Encrypt or equivalent): renewed every 1 to 3
    ///     months, it should be verified rather than pinned.
    /// </summary>
    public bool PubliclyTrusted { get; init; }

    /// <summary>
    ///     Result of each entry URL (main then fallbacks), tested one by one. The test succeeds if at least one responds: the others are
    ///     reported ("node 2 unreachable").
    /// </summary>
    public IReadOnlyList<EntryPointTestDto> EntryPoints { get; init; } = [];

    /// <summary>PBS: datastores visible to the token (0: missing rights, or server without a datastore).</summary>
    public int? DatastoreCount { get; init; }

    /// <summary>Connection successful but incomplete (token rights): what will not work, in plain words.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>PBS: effective rights of the token and commands to grant what is missing.</summary>
    public PbsAccessDto? PbsAccess { get; init; }
}

/// <summary>Short reference to a datacenter, embedded in the inventory objects.</summary>
public sealed record DatacenterRef(string Id, string Name, DatacenterProtection Protection);
