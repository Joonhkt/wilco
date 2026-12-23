namespace Entities.Models;

/// <summary>
///     Web links of a datacenter or PBS server (Web links page): generated when it is added (cluster nodes with their IP, datastores),
///     then kept in the database; opening the page never rereads Proxmox. The addresses are computed at display time from the active URL
///     (<see cref="Services.WebLinks" />).
/// </summary>
public sealed record EndpointLinksDto
{
    /// <summary>Datacenter or PBS server, as the caller sees it (active URL included).</summary>
    public required DatacenterDto Endpoint { get; init; }

    /// <summary>Generation date, null if the links could not be generated yet (infrastructure unreachable since it was added).</summary>
    public DateTimeOffset? GeneratedAt { get; init; }

    /// <summary>Cluster nodes (datacenter) or datastores (PBS), in display order.</summary>
    public IReadOnlyList<WebLinkTargetDto> Targets { get; init; } = [];
}

/// <summary>Target of a link: a node (name, IP for its direct interface) or a datastore (name only).</summary>
/// <param name="Name">Name of the node or datastore.</param>
/// <param name="Address">IP of the node, null for a datastore or a node whose address the cluster does not give.</param>
public sealed record WebLinkTargetDto(string Name, string? Address = null);
