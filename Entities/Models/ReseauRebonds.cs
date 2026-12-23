namespace Entities.Models;

// ============================================================================ hops ("route" command of the maintenance script)

/// <summary>Hop of a traceroute: its rank, the address that responded (null: no response, "*"), the latency in milliseconds.</summary>
public sealed record NetworkHopDto(int Index, string? Ip, double? Ms);

/// <summary>What the target of a Network report traceroute is.</summary>
public enum NetworkRouteTargetKind
{
    /// <summary>Main gateway of another datacenter.</summary>
    Gateway,

    Pbs
}

/// <summary>Target of a datacenter's hops: gateway of another datacenter, or known PBS.</summary>
public sealed record NetworkRouteTarget(string Ip, NetworkRouteTargetKind Kind, string Name, string? DatacenterId);

/// <summary>Path from a node to a target: first hop according to the routing table, then the traceroute hops.</summary>
public sealed record NetworkTraceDto
{
    public required string Target { get; init; }

    /// <summary>Name of the target (datacenter of the gateway, PBS name), filled in by the report; null: target unknown to the report.</summary>
    public string? TargetName { get; init; }

    public NetworkRouteTargetKind? TargetKind { get; init; }

    /// <summary>Datacenter of the target (that of the gateway, the one the PBS is attached to).</summary>
    public string? TargetDatacenterId { get; init; }

    /// <summary>First hop according to the routing table ("ip route get"); null: target on a network of the node (no gateway).</summary>
    public string? Via { get; init; }

    /// <summary>Outgoing interface according to the routing table.</summary>
    public string? Device { get; init; }

    /// <summary>No route to the target in the node's routing table.</summary>
    public bool NoRoute { get; init; }

    public IReadOnlyList<NetworkHopDto> Hops { get; init; } = [];

    /// <summary>The target responded to the traceroute.</summary>
    public bool Reached { get; init; }

    /// <summary>Hops to the target (rank of the hop where it responds); null: not reached, or no traceroute tool.</summary>
    public int? HopCount { get; init; }

    /// <summary>Latency to the target, in milliseconds.</summary>
    public double? Ms { get; init; }
}

/// <summary>Hops read on a node by the "route" command of the maintenance script, or the reason they were not.</summary>
public sealed record NetworkRoutesDto
{
    public required string DatacenterId { get; init; }
    public required string Node { get; init; }
    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Traceroute tool of the node (traceroute, mtr, tracepath); null: none, only the first hop is known.</summary>
    public string? Tool { get; init; }

    public string? DefaultGateway { get; init; }
    public string? DefaultDevice { get; init; }
    public IReadOnlyList<NetworkTraceDto> Traces { get; init; } = [];

    /// <summary>Cut off at the maximum duration per node (Parameters): the paths are those read up to that point.</summary>
    public bool Truncated { get; init; }

    /// <summary>Not read: why (no key, node not joined, offline, unreachable, script too old, no target…).</summary>
    public string? Error { get; init; }
}

/// <summary>Hops from a datacenter to a target, on the diagram: the shortest of the paths collected by its nodes.</summary>
public sealed record NetworkRouteSummaryDto
{
    /// <summary>Datacenter the traceroutes start from.</summary>
    public required string FromId { get; init; }

    public required NetworkRouteTarget Target { get; init; }

    /// <summary>Nodes that collected a path to the target, and those among them that reached it.</summary>
    public int Nodes { get; init; }

    public int ReachedBy { get; init; }

    /// <summary>Hops of the shortest path that reaches the target (null: no node reaches it).</summary>
    public int? HopCount { get; init; }

    public double? Ms { get; init; }

    /// <summary>Node of the selected path and its hops (the shortest that reaches the target, otherwise the first collected).</summary>
    public string? Node { get; init; }

    public IReadOnlyList<NetworkHopDto> Hops { get; init; } = [];
}
