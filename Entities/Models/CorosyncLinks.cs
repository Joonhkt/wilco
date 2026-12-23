namespace Entities.Models;

/// <summary>A corosync link of the cluster ("Corosync links" card): address of each node, priority, reachable nodes.</summary>
public sealed record CorosyncLinkDto
{
    /// <summary>Link number (0: the main one, never changed or removed by the application).</summary>
    public int Number { get; init; }

    /// <summary>Address of each node on this link (ringN_addr), by node name.</summary>
    public IReadOnlyDictionary<string, string> Addresses { get; init; } = new Dictionary<string, string>();

    /// <summary>knet priority (knet_link_priority); null: corosync default.</summary>
    public int? Priority { get; init; }

    /// <summary>Nodes reachable on this link (corosync-cfgtool -s); null: state not read (SSH key missing or script too old).</summary>
    public int? Reachable { get; init; }

    /// <summary>Reason not to remove this link (link 0, last reachable link); null: can be removed.</summary>
    public string? RemoveBlocked { get; init; }
}

/// <summary>Cluster node as seen by the links card: votes and presence.</summary>
public sealed record CorosyncLinkNodeDto(string Name, int Votes, bool Online);

/// <summary>Corosync links of a datacenter and quorum read just now.</summary>
public sealed record CorosyncLinksDto
{
    /// <summary>Cluster name (cluster_name), to type again to confirm a change.</summary>
    public string ClusterName { get; init; } = "";

    public bool Quorate { get; init; }
    public int VotesPresent { get; init; }
    public int VotesExpected { get; init; }

    /// <summary>Votes needed to keep the quorum (majority).</summary>
    public int VotesNeeded { get; init; }

    public bool QDevice { get; init; }
    public IReadOnlyList<CorosyncLinkNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<CorosyncLinkDto> Links { get; init; } = [];

    /// <summary>Reason not to touch any link now (incomplete quorum, node powered off, script too old, operation in progress); null: possible.</summary>
    public string? Blocked { get; init; }

    /// <summary>Nodes whose SSH key script is too old: the first action is to update the script.</summary>
    public IReadOnlyList<string> ScriptOutdated { get; init; } = [];

    /// <summary>Corosync link job in progress on this datacenter (the window follows it); null: none.</summary>
    public string? ActiveJobId { get; init; }
}

/// <summary>Change a corosync link (1 to 7): new address per node, priority, cluster name typed again.</summary>
public sealed record CorosyncLinkEditRequest
{
    public int Link { get; init; }
    public Dictionary<string, string> Addresses { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Wanted knet priority (0 to 255); null: unchanged if <see cref="ClearPriority" /> is false, otherwise removed.</summary>
    public int? Priority { get; init; }

    public bool ClearPriority { get; init; }

    /// <summary>Cluster name typed again (confirmation).</summary>
    public string Confirm { get; init; } = "";
}

/// <summary>Remove a corosync link (1 to 7): cluster name typed again.</summary>
public sealed record CorosyncLinkRemoveRequest
{
    public int Link { get; init; }
    public string Confirm { get; init; } = "";
}
