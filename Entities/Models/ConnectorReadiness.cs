using System.Text.Json.Serialization;

namespace Entities.Models;

// Configuration wizards of the Integrations page (Semaphore, Guacamole, Uptime Kuma, client registry): what a connector test reads, and
// what the application expects from each service (templates, environments, tags…), as badges.

/// <summary>State of a wizard badge: found, to fix, or plain information (optional).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReadinessState>))]
public enum ReadinessState
{
    Ok,
    ToFix,
    Info
}

/// <summary>What a badge checks.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReadinessKind>))]
public enum ReadinessKind
{
    /// <summary>Semaphore template named by a setting (VPN check, firewall rules, restart…).</summary>
    Template,

    /// <summary>Start of the name of the update templates ("Mettre à jour"): at least one template has it.</summary>
    UpdatePrefix,

    /// <summary>Expected Semaphore environment (".reference", ".regles").</summary>
    Environment,

    /// <summary>Variable of the deployment rules environment (vmid_base, roles, template_app…).</summary>
    Variable,

    /// <summary>Uptime Kuma: tags published by the status page (name of the client's tag).</summary>
    Tags,

    /// <summary>Uptime Kuma: certificate expiry published by the status page.</summary>
    Certificates
}

/// <summary>
///     A badge: what is expected (name of the template, environment, variable…) and whether it is found; <paramref name="Hint" /> says what
///     is wrong when it is found but unusable (deployment rule refused), on hover.
/// </summary>
public sealed record ReadinessCheckDto(ReadinessKind Kind, string Name, ReadinessState State, string? Hint = null);

/// <summary>What a connector test read, for its wizard: figures and badges (nothing is launched or changed).</summary>
public sealed record ConnectorReadinessDto
{
    /// <summary>Semaphore: projects visible with the token.</summary>
    public IReadOnlyList<SemaphoreProjectDto> Projects { get; init; } = [];

    /// <summary>Semaphore: project read (null: no project chosen).</summary>
    public int? ProjectId { get; init; }

    public int Templates { get; init; }
    public int Environments { get; init; }

    /// <summary>Guacamole: connections and groups visible to the service account, data source used.</summary>
    public int Connections { get; init; }

    public int Groups { get; init; }
    public string? DataSource { get; init; }

    /// <summary>Uptime Kuma: probes read on the status pages.</summary>
    public int Monitors { get; init; }

    /// <summary>Guacamole, Uptime Kuma: active clients of the registry, and those that have at least one connection (or one probe).</summary>
    public int Clients { get; init; }

    public int ClientsMatched { get; init; }

    /// <summary>What the application expects from the service, found or not.</summary>
    public IReadOnlyList<ReadinessCheckDto> Checks { get; init; } = [];
}

/// <summary>Client registry wizard: client datacenters (setting) and Semaphore state, without reading anything on Proxmox.</summary>
public sealed record RegistryReadinessDto
{
    /// <summary>Names in the "Client datacenters" setting.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Declared datacenters that have one of these names.</summary>
    public IReadOnlyList<DatacenterRef> Datacenters { get; init; } = [];

    /// <summary>Names in the setting that match no declared datacenter.</summary>
    public IReadOnlyList<string> Unknown { get; init; } = [];

    /// <summary>Semaphore configured and enabled.</summary>
    public bool SemaphoreConfigured { get; init; }

    /// <summary>Default Semaphore project (the clients' one), if configured.</summary>
    public int? SemaphoreProjectId { get; init; }
}
