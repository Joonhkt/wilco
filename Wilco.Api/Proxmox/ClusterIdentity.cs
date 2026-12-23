namespace Wilco.Api.Proxmox;

/// <summary>
///     Identity of a Proxmox cluster read from /cluster/status: its name and its nodes (name and address). A single node (without a cluster): its name,
///     its address and the fingerprint of the presented certificate when known (two "pve" nodes at 192.168.1.10 at two clients differ).
/// </summary>
internal sealed record ClusterIdentity(string? ClusterName, IReadOnlySet<string> Nodes, string? Fingerprint)
{
    /// <summary>Null: unknown identity (no named node, or single node without an address); never a refusal on an unknown identity.</summary>
    public static ClusterIdentity? From(IEnumerable<PveClusterStatusItem> status, string? fingerprint)
    {
        var items = status.ToList();
        var cluster = items.FirstOrDefault(s => s.Type == "cluster")?.Name is { Length: > 0 } name ? name : null;
        var nodes = items.Where(s => s.Type == "node" && !string.IsNullOrWhiteSpace(s.Name) && (cluster is not null || !string.IsNullOrWhiteSpace(s.Ip)))
            .Select(s => $"{s.Name!.Trim()}|{s.Ip?.Trim()}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return nodes.Count == 0 ? null : new ClusterIdentity(cluster, nodes, fingerprint);
    }

    /// <summary>
    ///     Same cluster: same name and at least one common node (name and address; a node added since changes nothing). Single node: same node and,
    ///     when both fingerprints are known, the same one.
    /// </summary>
    public bool SameAs(ClusterIdentity other) =>
        string.Equals(ClusterName, other.ClusterName, StringComparison.Ordinal) && Nodes.Overlaps(other.Nodes)
        && (ClusterName is not null || Fingerprint is null || other.Fingerprint is null
            || string.Equals(Fingerprint, other.Fingerprint, StringComparison.OrdinalIgnoreCase));
}
