namespace Entities.Models;

/// <summary>
///     Preview of an action on all the nodes of a datacenter (datacenter page, Administration › All nodes): what will be done on
///     each node, or why it will be skipped; <see cref="Blocked" />: nothing can be started (reason).
/// </summary>
public sealed record ClusterNodeOpsPreviewDto
{
    public required DatacenterRef Datacenter { get; init; }
    public IReadOnlyList<ClusterNodeOpDto> Nodes { get; init; } = [];
    public string? Blocked { get; init; }

    /// <summary>Job of the same action already in progress on this datacenter.</summary>
    public string? ActiveJobId { get; init; }
}

/// <summary>A node of the preview: what will be done (<see cref="Plan" />) or the reason for skipping it (<see cref="Skip" />).</summary>
public sealed record ClusterNodeOpDto
{
    public required string Node { get; init; }
    public string? Plan { get; init; }
    public string? Skip { get; init; }

    /// <summary>Certificates: expiry of the certificate presented by the node's interface.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>What is known about a node in order to renew its certificate: online, ACME configured, certificate presented (null: unreadable).</summary>
public sealed record CertificateNodeFacts(string Node, bool Online, bool Acme, NodeCertificateDto? Served, string? Error);

/// <summary>Way of renewing a node's certificate.</summary>
public enum CertificateRenewal
{
    /// <summary>Node skipped (reason in the preview).</summary>
    None,

    /// <summary>Certificate still valid beyond the renewal threshold: nothing to do (skipped, without a warning).</summary>
    Valid,

    /// <summary>ACME configured: new certificate ordered through the API (Proxmox task).</summary>
    Acme,

    /// <summary>Self-signed certificate of the cluster: regenerated through the SSH key (pvecm updatecerts --force).</summary>
    SelfSigned
}
