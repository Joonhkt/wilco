namespace Entities.Models;

/// <summary>"Align" a node whose Ceph is behind the others (Ceph page, "Mixed Ceph versions" banner).</summary>
public sealed record CephAlignRequest
{
    /// <summary>Outdated node, to be aligned with the most recent version.</summary>
    public required string Node { get; init; }
}
