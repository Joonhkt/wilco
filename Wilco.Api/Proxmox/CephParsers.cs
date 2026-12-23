using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of "ceph status" as returned by Proxmox (GET /nodes/{node}/ceph/status): status, with "health" replaced by
///     "ceph health detail", and full monmap / mgrmap added back by Proxmox since Octopus. Formats from Nautilus to Squid.
/// </summary>
internal static class CephStatusParser
{
    public static string? Health(JsonElement status) =>
        JsonRead.Text(JsonRead.Path(status, "health", "status")) ?? JsonRead.Text(JsonRead.Path(status, "health", "overall_status"));

    /// <summary>Active checks: the muted ones at the end, then errors before warnings.</summary>
    public static IReadOnlyList<CephCheckDto> Checks(JsonElement status)
    {
        if (JsonRead.Path(status, "health", "checks") is not { ValueKind: JsonValueKind.Object } checks)
            return [];
        var overall = Health(status) == "HEALTH_ERR" ? "HEALTH_ERR" : "HEALTH_WARN";
        return checks.EnumerateObject()
            .Select(check => new CephCheckDto
            {
                Code = check.Name,
                Severity = JsonRead.Text(JsonRead.Prop(check.Value, "severity")) ?? overall,
                Message = Summary(check.Value) ?? check.Name,
                Count = JsonRead.Int(JsonRead.Path(check.Value, "summary", "count")),
                Details = JsonRead.Array(JsonRead.Prop(check.Value, "detail"))
                    .Select(line => line.ValueKind == JsonValueKind.Object ? JsonRead.Text(JsonRead.Prop(line, "message")) : JsonRead.Text(line))
                    .OfType<string>()
                    .ToList(),
                Muted = JsonRead.Bool(JsonRead.Prop(check.Value, "muted"))
            })
            .OrderBy(c => c.Muted)
            .ThenByDescending(c => c.Severity == "HEALTH_ERR")
            .ThenBy(c => c.Code, StringComparer.Ordinal)
            .ToList();
    }

    public static CephOsdCountsDto Osds(JsonElement status)
    {
        var map = JsonRead.Prop(status, "osdmap");
        // Nautilus and earlier: counters in osdmap.osdmap.
        if (JsonRead.Prop(map, "osdmap") is { ValueKind: JsonValueKind.Object } inner)
            map = inner;
        return new CephOsdCountsDto
        {
            Total = JsonRead.Int(JsonRead.Prop(map, "num_osds")) ?? 0,
            Up = JsonRead.Int(JsonRead.Prop(map, "num_up_osds")) ?? 0,
            In = JsonRead.Int(JsonRead.Prop(map, "num_in_osds")) ?? 0
        };
    }

    /// <summary>Raw capacity (pgmap); null if Ceph does not give it.</summary>
    public static CephCapacityDto? Capacity(JsonElement status)
    {
        var pgmap = JsonRead.Prop(status, "pgmap");
        if (JsonRead.Long(JsonRead.Prop(pgmap, "bytes_total")) is not { } total || total <= 0)
            return null;
        var used = Math.Max(0, JsonRead.Long(JsonRead.Prop(pgmap, "bytes_used")) ?? 0);
        return new CephCapacityDto
        {
            Total = total,
            Used = used,
            Available = JsonRead.Long(JsonRead.Prop(pgmap, "bytes_avail")) ?? Math.Max(0, total - used),
            Stored = JsonRead.Long(JsonRead.Prop(pgmap, "data_bytes")) ?? 0
        };
    }

    /// <summary>Minimum release name of the monitors (reef, squid...).</summary>
    public static string? Release(JsonElement status) => JsonRead.Text(JsonRead.Path(status, "monmap", "min_mon_release_name"));

    public static IReadOnlyList<CephMonDto> Monitors(JsonElement status)
    {
        var names = JsonRead.Array(JsonRead.Prop(status, "quorum_names")).Select(n => JsonRead.Text(n)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var ranks = JsonRead.Array(JsonRead.Prop(status, "quorum")).Concat(JsonRead.Array(JsonRead.Path(status, "monmap", "quorum")))
            .Select(r => JsonRead.Int(r)).OfType<int>().ToHashSet();
        // A status is only served by monitors in quorum: without quorum detail, they are all part of it.
        var unknownQuorum = names.Count == 0 && ranks.Count == 0;
        return JsonRead.Array(JsonRead.Path(status, "monmap", "mons"))
            .Select(mon => (Name: JsonRead.Text(JsonRead.Prop(mon, "name")), Rank: JsonRead.Int(JsonRead.Prop(mon, "rank")), Address: Address(mon)))
            .Where(mon => mon.Name is not null)
            .Select(mon => new CephMonDto
            {
                Name = mon.Name!,
                Rank = mon.Rank,
                Address = mon.Address,
                InQuorum = unknownQuorum || names.Contains(mon.Name!) || (mon.Rank is { } rank && ranks.Contains(rank))
            })
            .OrderBy(mon => mon.Rank ?? int.MaxValue)
            .ThenBy(mon => mon.Name, StringComparer.Ordinal)
            .ToList();
    }

    public static CephManagersDto Managers(JsonElement status)
    {
        var mgr = JsonRead.Prop(status, "mgrmap");
        var standbys = JsonRead.Array(JsonRead.Prop(mgr, "standbys")).Select(s => JsonRead.Text(JsonRead.Prop(s, "name"))).OfType<string>().ToList();
        return new CephManagersDto
        {
            Active = JsonRead.Text(JsonRead.Prop(mgr, "active_name")),
            Available = JsonRead.Bool(JsonRead.Prop(mgr, "available")),
            Standbys = standbys,
            // Reduced Octopus status (without mgr dump): only the number of standby MGRs.
            StandbyCount = Math.Max(standbys.Count, JsonRead.Int(JsonRead.Prop(mgr, "num_standbys")) ?? 0)
        };
    }

    public static CephPgSummaryDto Pgs(JsonElement status)
    {
        var pgmap = JsonRead.Prop(status, "pgmap");
        var states = JsonRead.Array(JsonRead.Prop(pgmap, "pgs_by_state"))
            .Select(s => new CephPgStateDto { State = JsonRead.Text(JsonRead.Prop(s, "state_name")) ?? "?", Count = JsonRead.Int(JsonRead.Prop(s, "count")) ?? 0 })
            .Where(s => s.Count > 0)
            .OrderByDescending(s => s.Count)
            .ThenBy(s => s.State, StringComparer.Ordinal)
            .ToList();
        long Read(string name) => Math.Max(0, JsonRead.Long(JsonRead.Prop(pgmap, name)) ?? 0);
        return new CephPgSummaryDto
        {
            Total = JsonRead.Int(JsonRead.Prop(pgmap, "num_pgs")) ?? states.Sum(s => s.Count),
            States = states,
            DegradedObjects = Read("degraded_objects"),
            DegradedTotal = Read("degraded_total"),
            MisplacedObjects = Read("misplaced_objects"),
            MisplacedTotal = Read("misplaced_total"),
            UnfoundObjects = Read("unfound_objects"),
            RecoveringBytesPerSecond = Read("recovering_bytes_per_sec"),
            RecoveringObjectsPerSecond = Read("recovering_objects_per_sec"),
            ReadBytesPerSecond = Read("read_bytes_sec"),
            WriteBytesPerSecond = Read("write_bytes_sec"),
            ReadOpsPerSecond = Read("read_op_per_sec"),
            WriteOpsPerSecond = Read("write_op_per_sec"),
            Progress = Progress(status)
        };
    }

    /// <summary>Summary message: { message } object since Luminous, text before.</summary>
    private static string? Summary(JsonElement check) => JsonRead.Prop(check, "summary") is { } summary
        ? summary.ValueKind == JsonValueKind.Object ? JsonRead.Text(JsonRead.Prop(summary, "message")) : JsonRead.Text(summary)
        : null;

    /// <summary>Public address of a monitor: "10.0.0.1:6789/0" without the nonce, otherwise the first address of addrvec.</summary>
    private static string? Address(JsonElement mon)
    {
        var address = JsonRead.Text(JsonRead.Prop(mon, "public_addr")) ?? JsonRead.Text(JsonRead.Prop(mon, "addr"))
                      ?? JsonRead.Array(JsonRead.Path(mon, "public_addrs", "addrvec")).Select(a => JsonRead.Text(JsonRead.Prop(a, "addr"))).FirstOrDefault(a => a is not null);
        var slash = address?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        return slash > 0 ? address![..slash] : address;
    }

    /// <summary>Operations tracked by the progress module (global rebuild...): first line of the message and progress.</summary>
    private static IReadOnlyList<CephProgressDto> Progress(JsonElement status) =>
        JsonRead.Prop(status, "progress_events") is { ValueKind: JsonValueKind.Object } events
            ? events.EnumerateObject()
                .Select(e => (Message: JsonRead.Text(JsonRead.Prop(e.Value, "message"))?.Split('\n')[0].Trim(), Progress: JsonRead.Double(JsonRead.Prop(e.Value, "progress"))))
                .Where(e => !string.IsNullOrEmpty(e.Message))
                .Select(e => new CephProgressDto { Message = e.Message!, Progress = Math.Clamp(e.Progress ?? 0, 0, 1) })
                .ToList()
            : [];
}

/// <summary>OSD tree read: hosts and their OSDs (display), placements (PG computation), flags of the OSD map.</summary>
internal sealed record CephOsdTree(IReadOnlyList<CephOsdHostDto> Hosts, IReadOnlyList<CephPgOsd> Placements, IReadOnlyList<string> Flags)
{
    /// <summary>Each OSD with the typed buckets traversed from the root (distribution of the rules between sites).</summary>
    public IReadOnlyList<CephOsdChain> Chains { get; init; } = [];
}

/// <summary>
///     Reading of GET /nodes/{node}/ceph/osd: CRUSH tree (root → hosts → OSDs) built by Proxmox from "ceph osd df tree",
///     enriched with osd dump (in), pg dump (usage, latencies) and osd metadata. percent_used is a percentage there (0-100).
/// </summary>
internal static class CephOsdTreeParser
{
    /// <param name="tree">Proxmox response.</param>
    /// <param name="noHost">Name of the group of OSDs outside any host.</param>
    public static CephOsdTree Parse(JsonElement tree, string noHost)
    {
        var osds = new List<(CephOsdDto Osd, IReadOnlyList<(string Type, string Name)> Path, long Size)>();
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        var places = new Dictionary<string, (string? Site, string? Zone)>(StringComparer.Ordinal);
        foreach (var node in JsonRead.Array(JsonRead.Path(tree, "root", "children")))
            Walk(node, [], null, [], osds, versions, places);

        var hosts = osds.GroupBy(o => o.Osd.Host ?? noHost, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new CephOsdHostDto
            {
                Name = g.Key, Version = versions.GetValueOrDefault(g.Key), Site = places.GetValueOrDefault(g.Key).Site, Zone = places.GetValueOrDefault(g.Key).Zone,
                Osds = g.Select(o => o.Osd).OrderBy(o => o.Id).ToList()
            })
            .ToList();
        var placements = osds.Select(o => new CephPgOsd(o.Osd.Id, o.Path.Select(b => b.Name).ToList(), o.Osd.DeviceClass, o.Osd.In, o.Size)).ToList();
        var flags = (JsonRead.Text(JsonRead.Prop(tree, "flags")) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new CephOsdTree(hosts, placements, flags)
        {
            Chains = osds.Select(o => new CephOsdChain(o.Osd.DeviceClass, [.. o.Path, ("osd", o.Osd.Name)])
            {
                Places = o.Osd is { Status: "up", In: true } && (o.Osd.CrushWeight ?? 1) > 0
            }).ToList()
        };
    }

    /// <summary>
    ///     Walks down the tree: OSDs with their host and their buckets, version of each host, site and zone based on the buckets traversed under the
    ///     root (<see cref="CephSiteRules.Place" />: any level, datacenter and room first).
    /// </summary>
    private static void Walk(JsonElement node, IReadOnlyList<(string Type, string Name)> buckets, string? host, IReadOnlyList<(string Type, string Name)> chain,
        List<(CephOsdDto Osd, IReadOnlyList<(string Type, string Name)> Path, long Size)> osds, Dictionary<string, string> versions,
        Dictionary<string, (string? Site, string? Zone)> places)
    {
        var type = JsonRead.Text(JsonRead.Prop(node, "type"));
        var name = JsonRead.Text(JsonRead.Prop(node, "name"));
        if (type == "osd")
        {
            var (osd, size) = Osd(node, name, host ?? JsonRead.Text(JsonRead.Prop(node, "host")));
            osds.Add((osd, buckets, size));
            return;
        }

        if (type == "host" && name is not null)
        {
            host = name;
            if (JsonRead.Text(JsonRead.Prop(node, "version")) is { } version)
                versions[name] = version;
            if (CephSiteRules.Place(chain) is { Site: not null } place)
                places[name] = place;
        }
        else if (host is null && type is not (null or "root") && name is not null)
            chain = [.. chain, (type, name)];

        IReadOnlyList<(string Type, string Name)> path = name is null ? buckets : [.. buckets, (type ?? "", name)];
        foreach (var child in JsonRead.Array(JsonRead.Prop(node, "children")))
            Walk(child, path, host, chain, osds, versions, places);
    }

    /// <summary>
    ///     OSD of the tree and its raw size (PG computation). A down OSD has neither size nor usage ("—"): Proxmox gives worthless
    ///     leftovers for it (1 KiB, 0 %).
    /// </summary>
    private static (CephOsdDto Osd, long Size) Osd(JsonElement node, string? name, string? host)
    {
        var id = JsonRead.Int(JsonRead.Prop(node, "id")) ?? -1;
        var status = JsonRead.Text(JsonRead.Prop(node, "status")) ?? "unknown";
        var down = status is "down" or "destroyed";
        var size = JsonRead.Long(JsonRead.Prop(node, "total_space"));
        var total = down ? null : size;
        var used = down ? null : JsonRead.Long(JsonRead.Prop(node, "bytes_used"));
        var ratio = down ? null
            : total is > 0 && used is >= 0 ? (double)used.Value / total.Value
            : JsonRead.Double(JsonRead.Prop(node, "percent_used")) / 100;
        return (new CephOsdDto
        {
            Id = id,
            Name = name ?? $"osd.{id.ToString(CultureInfo.InvariantCulture)}",
            Host = host,
            DeviceClass = JsonRead.Text(JsonRead.Prop(node, "device_class")),
            Status = status,
            // "in" comes from osd dump: missing, we do not conclude that an OSD is out (the status counters are authoritative).
            In = JsonRead.Bool(JsonRead.Prop(node, "in"), fallback: true),
            UsedRatio = ratio is { } value ? Math.Clamp(value, 0, 1) : null,
            Total = total,
            Used = used,
            Pgs = JsonRead.Int(JsonRead.Prop(node, "pgs")),
            ApplyLatencyMs = JsonRead.Double(JsonRead.Prop(node, "apply_latency_ms")),
            CommitLatencyMs = JsonRead.Double(JsonRead.Prop(node, "commit_latency_ms")),
            CrushWeight = JsonRead.Double(JsonRead.Prop(node, "crush_weight")),
            Reweight = JsonRead.Double(JsonRead.Prop(node, "reweight")),
            Version = JsonRead.Text(JsonRead.Prop(node, "ceph_version_short")),
            Store = JsonRead.Text(JsonRead.Prop(node, "osdtype")),
            Device = JsonRead.Text(JsonRead.Prop(node, "blfsdev"))
        }, size ?? 0);
    }
}

/// <summary>
///     "step take" of a CRUSH rule: starting bucket, device class (null: all classes), type of the first
///     choose/chooseleaf step that follows (distribution level of the copies; null: none).
/// </summary>
internal sealed record CephCrushTake(string Bucket, string? DeviceClass, string? Domain = null, int? PerBucket = null);

/// <summary>CRUSH rule: name, identifier, starting buckets and their distribution level.</summary>
internal sealed record CephCrushRule(int? Id, string Name, IReadOnlyList<CephCrushTake> Takes)
{
    /// <summary>replicated, erasure ("type" line of the rule).</summary>
    public string Type { get; init; } = CephCrushTypes.Replicated;

    /// <summary>Shape that "New rule" creates: step take, step chooseleaf firstn 0 type X, step emit, nothing else.</summary>
    public bool Simple { get; init; }

    /// <summary>Shape said in plain words: simple, sites rule (choose firstn 0 then chooseleaf firstn N), or single-level erasure.</summary>
    public bool Readable { get; init; }

    /// <summary>
    ///     Does it distribute the copies between sites, based on the OSDs of the tree (<see cref="CephSiteRules.Spread" />); null: tree not read or
    ///     unreadable rule.
    /// </summary>
    public CephSpreadVerdict? Spread(IReadOnlyList<CephOsdChain>? osds, int? size = null) =>
        osds is null
            ? null
            : CephSiteRules.Spread(Name, Takes.Select(t => new CephRuleTake(t.Bucket, t.DeviceClass, t.Domain) { PerBucket = t.PerBucket }).ToList(), osds, size);
}

/// <summary>Rules of the decompiled CRUSH map returned by GET /nodes/{node}/ceph/crush (crushtool -d).</summary>
internal static partial class CephCrushMapParser
{
    [GeneratedRegex(@"^rule\s+(?<name>\S+)\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex RuleRegex();

    // "ruleset": maps from before Luminous.
    [GeneratedRegex(@"^(?:id|ruleset)\s+(?<id>-?\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^type\s+(?<type>\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TypeRegex();

    [GeneratedRegex(@"^step\s+chooseleaf\s+firstn\s+0\s+type\s+\S+$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleLeafRegex();

    [GeneratedRegex(@"^step choose firstn 0 type \S+$", RegexOptions.CultureInvariant)]
    private static partial Regex SitesChooseRegex();

    [GeneratedRegex(@"^step chooseleaf firstn [1-9]\d* type \S+$", RegexOptions.CultureInvariant)]
    private static partial Regex SitesLeafRegex();

    [GeneratedRegex(@"^step choose(?:leaf)? indep 0 type \S+$", RegexOptions.CultureInvariant)]
    private static partial Regex ErasureLeafRegex();

    [GeneratedRegex(@"^step\s+take\s+(?<bucket>\S+)(?:\s+class\s+(?<class>\S+))?", RegexOptions.CultureInvariant)]
    private static partial Regex TakeRegex();

    [GeneratedRegex(@"^step\s+choose(?:leaf)?\s+(?:firstn|indep)\s+(?<count>-?\d+)\s+type\s+(?<type>\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ChooseRegex();

    public static IReadOnlyList<CephCrushRule> Rules(string? crushMap)
    {
        var rules = new List<CephCrushRule>();
        if (string.IsNullOrWhiteSpace(crushMap))
            return rules;

        var lines = crushMap.Split('\n').Select(raw => (raw.IndexOf('#', StringComparison.Ordinal) is var c and >= 0 ? raw[..c] : raw).Trim())
            .Where(l => l.Length > 0).ToList();
        string? name = null;
        int? id = null;
        var type = CephCrushTypes.Replicated;
        var steps = new List<string>();
        var takes = new List<CephCrushTake>();
        // Last level read on a "firstn 1" step: a single bucket chosen, all the copies in it; the next step distributes.
        var single = false;
        var inner = false;
        foreach (var line in lines)
        {
            if (name is null)
            {
                if (RuleRegex().Match(line) is { Success: true } start)
                {
                    name = start.Groups["name"].Value;
                    id = null;
                    type = CephCrushTypes.Replicated;
                    steps = [];
                    takes = [];
                }

                continue;
            }

            if (line.StartsWith('}'))
            {
                // Shape said in plain words: simple, sites rule (choose firstn 0 then chooseleaf firstn N) or single-level erasure; the
                // "step set_…" (tries) do not change the shape.
                var shape = steps.Where(s => !s.StartsWith("step set_", StringComparison.Ordinal)).ToList();
                var simple = steps.Count == 3 && takes.Count == 1 && SimpleLeafRegex().IsMatch(steps[1]) && steps[2] == "step emit";
                var sites = shape.Count == 4 && takes.Count == 1 && SitesChooseRegex().IsMatch(shape[1]) && SitesLeafRegex().IsMatch(shape[2]) && shape[3] == "step emit";
                var erasure = type == CephCrushTypes.Erasure && shape.Count == 3 && takes.Count == 1 && ErasureLeafRegex().IsMatch(shape[1]) && shape[2] == "step emit";
                rules.Add(new CephCrushRule(id, name, takes) { Type = type, Simple = simple, Readable = simple || sites || erasure });
                name = null;
                continue;
            }

            if (line.StartsWith("step", StringComparison.Ordinal))
                steps.Add(string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            if (TypeRegex().Match(line) is { Success: true } typeMatch)
            {
                type = typeMatch.Groups["type"].Value;
            }
            else if (IdRegex().Match(line) is { Success: true } idMatch)
                id = int.TryParse(idMatch.Groups["id"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            else if (TakeRegex().Match(line) is { Success: true } take)
            {
                takes.Add(new CephCrushTake(take.Groups["bucket"].Value, take.Groups["class"].Success ? take.Groups["class"].Value : null));
                (single, inner) = (false, false);
            }
            // Distribution level: the first choose/chooseleaf step after each "step take" (choose datacenter then chooseleaf host:
            // datacenter), except "firstn 1" (choose firstn 1 datacenter then chooseleaf host: host, all the copies in one site).
            // The step after says how many copies go into each bucket of the level ("chooseleaf firstn 2 type host": 2; 0: all).
            else if (ChooseRegex().Match(line) is { Success: true } choose && takes.Count > 0)
            {
                var count = int.Parse(choose.Groups["count"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                if (takes[^1].Domain is null || single)
                {
                    takes[^1] = takes[^1] with { Domain = choose.Groups["type"].Value };
                    single = count == 1;
                }
                else if (!inner)
                {
                    takes[^1] = takes[^1] with { PerBucket = count >= 0 ? count : null };
                    inner = true;
                }
            }
        }

        return rules;
    }
}

/// <summary>Flags set on the cluster: GET /cluster/ceph/flags, failing that the list of osd dump or the OSDMAP_FLAGS alert.</summary>
internal static partial class CephFlagsParser
{
    /// <summary>Settable flags (those that Proxmox lists), in display order.</summary>
    public static readonly IReadOnlyList<string> Known =
        ["noout", "norebalance", "norecover", "nobackfill", "noscrub", "nodeep-scrub", "noup", "nodown", "noin", "pause", "notieragent"];

    [GeneratedRegex(@"^(?<flags>[a-z,_-]+) flag\(s\) set", RegexOptions.CultureInvariant)]
    private static partial Regex CheckRegex();

    /// <summary>{ name, description, value } elements of GET /cluster/ceph/flags whose value is set (1 or true).</summary>
    public static IReadOnlyList<CephFlagDto> FromApi(JsonElement flags) =>
        JsonRead.Array(flags)
            .Where(f => JsonRead.Bool(JsonRead.Prop(f, "value")))
            .Select(f => (Name: JsonRead.Text(JsonRead.Prop(f, "name")), Description: JsonRead.Text(JsonRead.Prop(f, "description"))))
            .Where(f => f.Name is not null)
            .Select(f => new CephFlagDto { Name = f.Name!, Description = f.Description })
            .OrderBy(f => Order(f.Name))
            .ToList();

    /// <summary>Description of each flag of GET /cluster/ceph/flags, set or not ("Ceph paused" window).</summary>
    public static IReadOnlyDictionary<string, string?> Descriptions(JsonElement flags) =>
        JsonRead.Array(flags)
            .Select(f => (Name: JsonRead.Text(JsonRead.Prop(f, "name")), Description: JsonRead.Text(JsonRead.Prop(f, "description"))))
            .Where(f => f.Name is not null)
            .GroupBy(f => f.Name!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Description, StringComparer.Ordinal);

    /// <summary>Flags of an osd dump list ("noout,sortbitwise,..."): only the settable flags are kept.</summary>
    public static IReadOnlyList<CephFlagDto> FromList(IEnumerable<string> flags)
    {
        var set = flags.ToHashSet(StringComparer.Ordinal);
        // "pause" appears in osd dump as pauserd + pausewr.
        if (set.Contains("pauserd") && set.Contains("pausewr"))
            set.Add("pause");
        return Known.Where(set.Contains).Select(f => new CephFlagDto { Name = f }).ToList();
    }

    /// <summary>Flags quoted by the OSDMAP_FLAGS alert ("noout,norebalance flag(s) set").</summary>
    public static IReadOnlyList<string> FromCheck(string? message) =>
        message is not null && CheckRegex().Match(message) is { Success: true } match
            ? match.Groups["flags"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

    private static int Order(string name)
    {
        for (var i = 0; i < Known.Count; i++)
        {
            if (Known[i] == name)
                return i;
        }

        return Known.Count;
    }
}
