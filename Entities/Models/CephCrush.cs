namespace Entities.Models;

/// <summary>
///     CRUSH rule read from the map ("CRUSH rules" tab of the Ceph page): type, root, distribution level, disk
///     class and pools that use it. Rules: <see cref="Entities.Services.CephCrushRuleRules" />.
/// </summary>
public sealed record CephCrushRuleDto
{
    public int? Id { get; init; }

    public required string Name { get; init; }

    /// <summary>replicated, erasure (or the type as Ceph writes it).</summary>
    public string Type { get; init; } = CephCrushTypes.Replicated;

    /// <summary>Bucket of the first "step take"; null: none.</summary>
    public string? Root { get; init; }

    /// <summary>Disk class of the first "step take"; null: all disks.</summary>
    public string? DeviceClass { get; init; }

    /// <summary>Type of the first choose/chooseleaf step (host, room, datacenter…); null: none.</summary>
    public string? Domain { get; init; }

    /// <summary>Maximum copies per bucket of the level (site rules, "chooseleaf firstn 2"); null: one per bucket.</summary>
    public int? PerBucket { get; init; }

    /// <summary>Shape created by "New rule": a single take, one chooseleaf firstn 0, emit.</summary>
    public bool Simple { get; init; }

    /// <summary>Shape stated in plain text: simple, site rule, or single-level erasure; otherwise "to be read in Ceph".</summary>
    public bool Readable { get; init; }

    /// <summary>Pools that use it, sorted.</summary>
    public IReadOnlyList<string> Pools { get; init; } = [];
}

/// <summary>CRUSH rule types as Ceph writes them.</summary>
public static class CephCrushTypes
{
    public const string Replicated = "replicated";
    public const string Erasure = "erasure";
}

/// <summary>Level present under a root of the CRUSH tree (host, room, datacenter…) and its buckets, sorted.</summary>
public sealed record CephCrushLevelDto(string Type, IReadOnlyList<string> Buckets)
{
    public int Count => Buckets.Count;

    /// <summary>Buckets of the level that hold at least one OSD of the class (key: class).</summary>
    public IReadOnlyDictionary<string, int> ByClass { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Buckets of the level that hold at least one OSD that places data ("up", "in", weight above 0); null: not computed (all).</summary>
    public int? Placing { get; init; }

    /// <summary>Like <see cref="ByClass" />, counting only the OSDs that place data; null: not computed.</summary>
    public IReadOnlyDictionary<string, int>? PlacingByClass { get; init; }
}

/// <summary>Disk class present under a root and its number of OSDs.</summary>
public sealed record CephCrushClassDto(string Class, int Osds);

/// <summary>Root of the CRUSH tree: its levels (from the top down to the nodes, osd excluded) and its disk classes.</summary>
public sealed record CephCrushRootDto
{
    public required string Name { get; init; }

    public int Osds { get; init; }

    public IReadOnlyList<CephCrushLevelDto> Levels { get; init; } = [];

    public IReadOnlyList<CephCrushClassDto> Classes { get; init; } = [];
}

/// <summary>"New CRUSH rule" or "Edit" (simple replicated rule): name, root, one copy per level, class (null: all).</summary>
public sealed record CephCrushRuleRequest
{
    public string Name { get; init; } = "";

    public string Root { get; init; } = "default";

    public string Domain { get; init; } = "host";

    public string? DeviceClass { get; init; }
}

/// <summary>Refusal of a request, field by field (null: valid).</summary>
public sealed record CephCrushRuleErrors(string? Name, string? Root, string? Domain, string? DeviceClass)
{
    public string? First => Name ?? Root ?? Domain ?? DeviceClass;
}
