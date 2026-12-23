using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Ceph of the fake cluster, in the real format of Proxmox 9 / Ceph Squid: status (ceph status + health detail, mon dump and mgr dump
///     added back by Proxmox), pools, OSD tree, flags and decompiled CRUSH map. Demo scenario (seed 1): maintenance in
///     progress (noout flag set), a few PGs recovering after a node came back, ceph-bulk has too few PGs, a recent crash
///     muted, a node still on 19.2.2. The second fake cluster (seed 2) has no Ceph: each endpoint answers like a node
///     without pveceph ("binary not installed"), until it is set up through the API (FakePveState.CephSetup: installation, init, MON, MGR,
///     OSDs on its free disks).
/// </summary>
public sealed partial class FakePveState
{
    private const long CephTib = 1L << 40;
    private const int CephOsdsPerNode = 4;

    /// <summary>Raw size of an OSD: 12 OSDs of 5.25 TiB = 63 TiB for the 3 nodes of the demo.</summary>
    private const long CephOsdSize = 21 * CephTib / 4;

    /// <summary>Average raw usage of an OSD: 39 TiB over 12 OSDs (13 TiB of data replicated 3 times).</summary>
    private const long CephOsdUsed = 13 * CephTib / 4;

    private const string CephFsid = "4b9c1d2e-7f3a-4c5b-9e8d-1a2b3c4d5e6f";

    /// <summary>Remplissage relatif de chaque OSD (moyenne 1) : de 58 a 66 % d'occupation.</summary>
    private static readonly double[] _CephOsdFill = [0.95, 1.03, 0.98, 1.05, 0.97, 1.02, 1.00, 0.94, 1.06, 0.98, 1.02, 1.00];

    /// <summary>Flags of GET /cluster/ceph/flags, with the Proxmox description (sorted by name, like Proxmox).</summary>
    private static readonly (string Name, string Description)[] _CephFlagList =
    [
        ("nobackfill", "Backfilling of PGs is suspended."),
        ("nodeep-scrub", "Deep Scrubbing is disabled."),
        ("nodown", "OSD failure reports are being ignored, such that the monitors will not mark OSDs down."),
        ("noin", "OSDs that were previously marked out will not be marked back in when they start."),
        ("noout", "OSDs will not automatically be marked out after the configured interval."),
        ("norebalance", "Rebalancing of PGs is suspended."),
        ("norecover", "Recovery of PGs is suspended."),
        ("noscrub", "Scrubbing is disabled."),
        ("notieragent", "Cache tiering activity is suspended."),
        ("noup", "OSDs are not allowed to start."),
        ("pause", "Pauses read and writes.")
    ];

    /// <summary>Flags always present in osd dump (not settable through Proxmox).</summary>
    private static readonly string[] _CephPermanentFlags = ["sortbitwise", "recovery_deletes", "purged_snapdirs", "pglog_hardlimit"];

    private static readonly string[] _CephMonFeatures =
        ["kraken", "luminous", "mimic", "osdmap-prune", "nautilus", "octopus", "pacific", "elector-pinging", "quincy", "reef", "squid"];

    private static readonly string[] _CephMgrModules = ["iostat", "nfs", "restful"];

    /// <summary>Flags set (at the start: those of the options, noout for the demo scenario), changeable by PUT /cluster/ceph/flags.</summary>
    /// <summary>pg_autoscale_mode values written by PUT /nodes/{node}/ceph/pool/{name} (otherwise that of the scenario).</summary>
    private readonly Dictionary<string, string> _CephAutoscale = new(StringComparer.Ordinal);

    /// <summary>Size quota set by "ceph-pool-quota" (bytes); absent: none.</summary>
    private readonly Dictionary<string, long> _CephQuotas = new(StringComparer.Ordinal);

    /// <summary>pg_num values written by PUT /nodes/{node}/ceph/pool/{name} (otherwise that of the scenario).</summary>
    private readonly Dictionary<string, int> _CephPgNums = new(StringComparer.Ordinal);

    /// <summary>Ceph site of each node and its zone (datacenter and room buckets set by "crush-site" of the maintenance script).</summary>
    private readonly Dictionary<string, (string Site, string? Zone)> _CephSites = new(StringComparer.Ordinal);

    /// <summary>Placement rules created by "crush-rule" (argument 1, 2 or 2z → rule number).</summary>
    private readonly SortedDictionary<string, int> _CephSiteRules = new(StringComparer.Ordinal);

    /// <summary>Rule and copies written by PUT /nodes/{node}/ceph/pool/{name} (crush_rule, size, min_size).</summary>
    private readonly Dictionary<string, (string Rule, int RuleId, int Size, int MinSize)> _CephPoolRules = new(StringComparer.Ordinal);

    private HashSet<string>? _CephFlagSet;

    // Ceph set up through the API: no flags at the start.
    private HashSet<string> _CephFlags => _CephFlagSet ??= new HashSet<string>(ScenarioCeph ? Options.CephFlags : [], StringComparer.Ordinal);

    internal Dictionary<string, object?> CephStatus(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var osds = CephOsds();
            var online = CephMonNodes().Select((n, rank) => (Node: n, Rank: rank)).Where(m => m.Node.Online && !_CephMonsOut.Contains(m.Node.Name)).ToList();
            var checks = CephChecks(osds);
            var active = checks.Where(c => !c.Muted).ToList();
            var health = active.Any(c => c.Severity == "HEALTH_ERR") ? "HEALTH_ERR" : active.Count > 0 ? "HEALTH_WARN" : "HEALTH_OK";
            var total = osds.Sum(o => o.Size);
            var used = ScenarioCeph ? CephOsdUsed * osds.Count : osds.Sum(o => o.Used);
            return new Dictionary<string, object?>
            {
                ["fsid"] = CephFsid,
                ["health"] = new Dictionary<string, object?>
                {
                    ["status"] = health,
                    ["checks"] = checks.ToDictionary(c => c.Code, c => (object?)new Dictionary<string, object?>
                    {
                        ["severity"] = c.Severity,
                        ["summary"] = new Dictionary<string, object?> { ["message"] = c.Message, ["count"] = c.Count },
                        ["detail"] = c.Detail.Select(d => new Dictionary<string, object?> { ["message"] = d }).ToList(),
                        ["muted"] = c.Muted
                    }),
                    ["mutes"] = checks.Where(c => c.Muted).Select(c => new Dictionary<string, object?>
                    {
                        ["code"] = c.Code, ["sticky"] = false, ["summary"] = c.Message, ["count"] = c.Count
                    }).ToList()
                },
                ["election_epoch"] = 42,
                ["quorum"] = online.Select(m => m.Rank).ToList(),
                ["quorum_names"] = online.Select(m => m.Node.Name).ToList(),
                ["quorum_age"] = 3283200,
                ["monmap"] = CephMonDump(online.Select(m => m.Rank).ToList()),
                ["osdmap"] = new Dictionary<string, object?>
                {
                    ["epoch"] = 1843, ["num_osds"] = osds.Count, ["num_up_osds"] = osds.Count(o => o.Up), ["osd_up_since"] = 1727950112,
                    ["num_in_osds"] = osds.Count(o => o.In), ["osd_in_since"] = 1701864000, ["num_remapped_pgs"] = 0
                },
                ["pgmap"] = ScenarioCeph ? CephPgMap(used, total) : BuiltCephPgMap(osds, used, total),
                ["fsmap"] = new Dictionary<string, object?> { ["epoch"] = 1, ["by_rank"] = new List<object>(), ["up:standby"] = 0 },
                ["mgrmap"] = CephMgrDump(CephMgrNodes().Where(n => n.Online).ToList()),
                ["servicemap"] = new Dictionary<string, object?> { ["epoch"] = 7, ["modified"] = "2026-09-28T07:41:12.418237+0000", ["services"] = new Dictionary<string, object?>() },
                ["progress_events"] = ScenarioCeph && Rebuilding()
                    ? new Dictionary<string, object?>
                    {
                        ["7f3e2c1a-58d4-4b6e-9a0f-3c2d1e0b9a87"] = new Dictionary<string, object?>
                        {
                            ["message"] = "Global Recovery Event (2m)\n      [=====================.......] (remaining: 38s)", ["progress"] = 0.74,
                            ["add_to_ceph_s"] = true
                        }
                    }
                    : new Dictionary<string, object?>()
            };
        }
    }

    /// <summary>Objects of the scenario, and their copies (3 replicas).</summary>
    private const long CephObjects = 1161744;

    private const long CephObjectCopies = 3 * CephObjects;

    /// <summary>Recovery in progress (called under lock): that of the scenario or of a returning node, as long as no OSD is missing.</summary>
    private bool Rebuilding() => _Nodes.All(n => n.Online) && CephIncident() is null && CephRecovering();

    /// <summary>
    ///     pgmap of "ceph status" (called under lock): like Ceph, the counters of degraded, misplaced or unfound objects and the recovery
    ///     rates only appear in it when they are not zero.
    /// </summary>
    private Dictionary<string, object?> CephPgMap(long used, long total)
    {
        var map = new Dictionary<string, object?>
        {
            ["pgs_by_state"] = CephPgStates(),
            ["num_pgs"] = 161, ["num_pools"] = 3, ["num_objects"] = CephObjects, ["data_bytes"] = 13 * CephTib, ["bytes_used"] = used,
            ["bytes_avail"] = total - used, ["bytes_total"] = total
        };
        var incident = CephIncident();
        var (degraded, misplaced, unfound) = CephHostDown() ? (CephObjects, 0L, 0L)
            : incident is { } current ? (current.DegradedObjects, current.MisplacedObjects, current.UnfoundObjects)
            : CephRecovering() ? (1873L, 0L, 0L)
            : (0L, 0L, 0L);
        void Counter(string name, long count, long of)
        {
            if (count <= 0)
                return;
            map[$"{name}_objects"] = count;
            map[$"{name}_total"] = of;
            map[$"{name}_ratio"] = Math.Round((double)count / of, 6);
        }

        Counter("degraded", degraded, CephObjectCopies);
        Counter("misplaced", misplaced, CephObjectCopies);
        Counter("unfound", unfound, CephObjects);
        if (Rebuilding())
        {
            map["recovering_objects_per_sec"] = 38;
            map["recovering_bytes_per_sec"] = 157286400;
            map["recovering_keys_per_sec"] = 0;
            map["num_objects_recovered"] = 2214;
            map["num_bytes_recovered"] = 9286451200L;
            map["num_keys_recovered"] = 0;
        }

        map["read_bytes_sec"] = LiveCeph(4718592, 1);
        map["write_bytes_sec"] = LiveCeph(12582912, 2);
        map["read_op_per_sec"] = LiveCeph(212, 3);
        map["write_op_per_sec"] = LiveCeph(487, 4);
        return map;
    }

    /// <summary>GET /nodes/{node}/ceph/pool: RBD storages ceph-vm and ceph-bulk (rule replicated_ssd) and internal pool .mgr.</summary>
    internal List<Dictionary<string, object?>> CephPools(string node)
    {
        lock (_Lock)
        {
            var pools = CephPoolsAsBuilt(node);
            foreach (var pool in pools)
            {
                if (_CephPoolRules.TryGetValue((string)pool["pool_name"]!, out var set))
                    (pool["crush_rule_name"], pool["crush_rule"], pool["size"], pool["min_size"]) = (set.Rule, set.RuleId, set.Size, set.MinSize);
                else if (Options.CephZones is not null && (string?)pool["type"] != "erasure")
                    (pool["crush_rule_name"], pool["crush_rule"]) = (ZoneRule, ZoneRuleId);
                if (_CephAutoscale.TryGetValue((string)pool["pool_name"]!, out var mode))
                    pool["pg_autoscale_mode"] = mode;
                if (_CephRatios.TryGetValue((string)pool["pool_name"]!, out var ratio))
                    pool["target_size_ratio"] = ratio == 0 ? null : ratio;
            }

            pools.RemoveAll(p => _CephPoolsDestroyed.Contains((string)p["pool_name"]!));
            return pools;
        }
    }

    private List<Dictionary<string, object?>> CephPoolsAsBuilt(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var osds = CephOsds().Count;
            // %USED of ceph df: used / (used + raw available of the rule).
            var available = (CephOsdSize - CephOsdUsed) * osds;
            // Data pools created through the API (Configure Ceph): 32 PGs, empty.
            var built = _CephBuild.Pools.Select((name, i) =>
            {
                var (size, minSize) = _CephBuild.PoolSizes.GetValueOrDefault(name, (3, 2));
                // Pool created by "New pool" or "New CephFS": its PGs, mode, rule and usage; otherwise 32 PGs, rbd.
                var spec = _CephPoolSpecs.GetValueOrDefault(name) ?? new FakeCephPoolSpec(32, "on", "replicated_rule", "rbd");
                return CephPool((ScenarioCeph ? 4 : 2) + i, name, spec.PgNum, spec.PgNum, spec.Autoscale, CephRuleIds().GetValueOrDefault(spec.Rule), spec.Rule, 0,
                    CephOsds().Sum(o => o.Size - o.Used) / size, null, spec.Application, size, minSize);
            });
            // Ceph set up through the API: the internal pool .mgr, created with the first manager, and those created afterwards.
            if (!ScenarioCeph)
            {
                return
                [
                    .. _CephBuild.Managers.Count == 0 || osds == 0
                        ? []
                        : new[] { CephPool(1, ".mgr", 1, 1, "on", 0, "replicated_rule", 3 * 1677721L, CephOsds().Sum(o => o.Size - o.Used), null, "mgr") },
                    .. built
                ];
            }

            return
            [
                CephPool(1, ".mgr", 1, 1, "on", 0, "replicated_rule", 3 * 1677721L, available, null, "mgr"),
                // Raw usage (3 copies): that of the cluster's ceph-vm and ceph-bulk storages (4 and 9 TiB in Paris, 5 and 7 TiB in Metz).
                Options.Seed == 1
                    ? CephPool(2, "ceph-vm", PgNum("ceph-vm", 128), 64, "warn", 1, "replicated_ssd", 12 * CephTib, available, null, "rbd")
                    : CephPool(2, "ceph-vm", PgNum("ceph-vm", 128), 128, "on", 1, "replicated_ssd", 15 * CephTib, available, null, "rbd"),
                Options.Seed == 1
                    ? CephPool(3, "ceph-bulk", PgNum("ceph-bulk", 32), 256, "warn", 1, "replicated_ssd", 27 * CephTib, available, 0.6, "rbd")
                    : CephPool(3, "ceph-bulk", PgNum("ceph-bulk", 256), 256, "on", 1, "replicated_ssd", 21 * CephTib, available, 0.6, "rbd"),
                .. built
            ];
        }
    }

    /// <summary>
    ///     PUT /nodes/{node}/ceph/pool/{name} (pg_num=…), Sys.Modify privilege on /: "cephsetpool" task; unknown pool: 500; pg_num out of
    ///     bounds: 400, like Proxmox.
    /// </summary>
    internal string SetCephPool(string node, string name, string? pgNum, string? crushRule = null, string? size = null, string? minSize = null, string? autoscale = null)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            EnsureAllowed("/", "Sys.Modify");
            if (CephPools(node).FirstOrDefault(p => (string?)p["pool_name"] == name) is not { } pool)
                throw new FakePveException(500, $"pool '{name}' does not exist");
            if (crushRule is not null || size is not null || minSize is not null)
            {
                // Rule and copies (pveceph pool set --crush_rule --size --min_size): the rule must exist in the CRUSH map.
                var rule = crushRule ?? (string)pool["crush_rule_name"]!;
                var ruleId = CephRuleIds().TryGetValue(rule, out var id) ? id : throw new FakePveException(500, $"crush_rule '{rule}' does not exist");
                var copies = size is null ? (int)pool["size"]! : int.TryParse(size, CultureInfo.InvariantCulture, out var s) && s is >= 1 and <= 7 ? s
                    : throw FakePveException.Param("size", "value must have a maximum value of 7");
                var least = minSize is null ? (int)pool["min_size"]! : int.TryParse(minSize, CultureInfo.InvariantCulture, out var m) && m is >= 1 and <= 7 ? m
                    : throw FakePveException.Param("min_size", "value must have a maximum value of 7");
                var remap = Options.CephRemapLag > 0 && (string?)pool["crush_rule_name"] != rule;
                return NewTask(node, "cephsetpool", name, () =>
                    {
                        if (remap)
                            _CephRemapAt = DateTimeOffset.UtcNow.AddSeconds(Options.CephRemapLag);
                        _CephPoolRules[name] = (rule, ruleId, copies, least);
                    },
                    $"pool {name}: applying crush_rule = {rule}, size = {copies}, min_size = {least}");
            }

            // Any existing pool (read above), including those created by wilco.
            if (autoscale is not null)
            {
                // pg_autoscale_mode alone (pveceph pool set --pg_autoscale_mode): on, warn or off.
                if (autoscale is not ("on" or "warn" or "off"))
                    throw FakePveException.Param("pg_autoscale_mode", "value 'x' does not have a value in the enumeration 'off, on, warn'");
                return NewTask(node, "cephsetpool", name, () => _CephAutoscale[name] = autoscale, $"pool {name}: applying pg_autoscale_mode = {autoscale}");
            }

            if (!int.TryParse(pgNum, CultureInfo.InvariantCulture, out var pg) || pg is < 1 or > 32768)
                throw FakePveException.Param("pg_num", "value must have a minimum value of 1");
            return NewTask(node, "cephsetpool", name, () => _CephPgNums[name] = pg, $"pool {name}: applying pg_num = {pg}");
        }
    }

    /// <summary>Start of the simulated PG movement after a rule change (FAKEPVE_CEPH_REMAP_LAG), null: none.</summary>
    private DateTimeOffset? _CephRemapAt;

    /// <summary>Per-zone rule (FAKEPVE_CEPH_ZONES): one copy per room, set on all pools at the start.</summary>
    private const string ZoneRule = "rep-zone";

    private const int ZoneRuleId = 2;

    /// <summary>
    ///     FAKEPVE_CEPH_ZONES: nodes placed at the start, "spread" one site and one zone each (dc1/salle1…), "shared" the first two in
    ///     site dc1 in two zones (salle1, salle2), the others one site each.
    /// </summary>
    private void SeedCephZones()
    {
        if (Options.CephZones is not { } mode || !ScenarioCeph)
            return;
        for (var i = 0; i < _Nodes.Count; i++)
        {
            var site = mode == "shared" ? Math.Max(1, i) : i + 1;
            _CephSites[_Nodes[i].Name] = ($"dc{site}", $"salle{i + 1}");
        }
    }

    /// <summary>Rules of the map: the original ones, then those created by "crush-rule".</summary>
    private Dictionary<string, int> CephRuleIds()
    {
        var rules = new Dictionary<string, int>(StringComparer.Ordinal) { ["replicated_rule"] = 0, ["replicated_ssd"] = 1 };
        if (Options.CephZones is not null)
            rules[ZoneRule] = ZoneRuleId;
        foreach (var (argument, id) in _CephSiteRules)
            rules[SiteRuleName(argument)] = id;
        // CRUSH rules tab: removed rules taken out, created rules added.
        foreach (var gone in rules.Keys.Where(n => !BaseRuleKept(n)).ToList())
            rules.Remove(gone);
        foreach (var (name, rule) in _CephCustomRules)
            rules[name] = rule.Id;
        return rules;
    }

    /// <summary>Rule created by "crush-rule &lt;argument&gt;": wilco_hosts_classe for "h_classe", otherwise wilco_sites_argument.</summary>
    private static string SiteRuleName(string argument) =>
        argument.StartsWith("h_", StringComparison.Ordinal) ? "wilco_hosts_" + argument[2..] : "wilco_sites_" + argument;

    /// <summary>
    ///     "crush-site &lt;site|site/zone|_&gt;" of the maintenance script (as root): the node placed in its site (datacenter bucket created if
    ///     missing), and in its zone (room bucket under the site), or put back under the root; a zone moved to another site takes its
    ///     nodes there; empty sites and zones disappear on their own (they are only the values of the table).
    /// </summary>
    internal FakeShellAnswer CephMoveToSite(string node, string site, string? zone = null)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var moved = new List<string>();
            if (site == "_")
            {
                _CephSites.Remove(node);
                moved.Add($"moved item id -3 name '{node}' to location {{root=default}} in crush map");
            }
            else
            {
                if (!_CephSites.Values.Any(p => p.Site == site))
                    moved.Add($"added bucket {site} type datacenter to crush map");
                if (zone is not null)
                {
                    if (!_CephSites.Values.Any(p => p.Zone == zone))
                        moved.Add($"added bucket {zone} type room to crush map");
                    foreach (var other in _CephSites.Where(p => p.Value.Zone == zone && p.Value.Site != site).Select(p => p.Key).ToList())
                        _CephSites[other] = (site, zone);
                    moved.Add($"moved item id -110 name '{zone}' to location {{datacenter={site}}} in crush map");
                }

                _CephSites[node] = (site, zone);
                moved.Add(zone is null
                    ? $"moved item id -3 name '{node}' to location {{datacenter={site}}} in crush map"
                    : $"moved item id -3 name '{node}' to location {{room={zone}}} in crush map");
            }

            moved.Add($"site={site}{(zone is null ? "" : "/" + zone)}");
            return new FakeShellAnswer(0, moved);
        }
    }

    /// <summary>
    ///     "crush-rule &lt;1|2|2z[_classe]|h_classe&gt;": the wilco_sites_… (or wilco_hosts_classe) rule, created if missing (number following the
    ///     highest one); a class without any disk (all the demo OSDs are ssd) is refused, like crushtool.
    /// </summary>
    internal FakeShellAnswer CephCreateSiteRule(string argument)
    {
        lock (_Lock)
        {
            EnsureCeph();
            var deviceClass = argument.Split('_', 2) is [_, var rest] ? rest : null;
            if (deviceClass is not null && deviceClass != "ssd")
                return new FakeShellAnswer(1, [$"Error EINVAL: device class {deviceClass} does not exist"]);
            if (!_CephSiteRules.ContainsKey(argument))
                _CephSiteRules[argument] = CephRuleIds().Values.Max() + 1;
            return new FakeShellAnswer(0, [$"rule={SiteRuleName(argument)}"]);
        }
    }

    /// <summary>Names of the rules of the CRUSH map, sorted (tests).</summary>
    internal IReadOnlyList<string> CephRuleNames()
    {
        lock (_Lock)
            return [.. CephRuleIds().Keys.Order(StringComparer.Ordinal)];
    }

    /// <summary>"crush-rule-prune": the wilco_sites_… and wilco_hosts_… rules that no pool uses are removed (ceph osd crush rule rm).</summary>
    internal FakeShellAnswer CephPruneSiteRules()
    {
        lock (_Lock)
        {
            EnsureCeph();
            var used = _CephPoolRules.Values.Select(r => r.Rule).ToHashSet(StringComparer.Ordinal);
            var output = new List<string>();
            foreach (var argument in _CephSiteRules.Keys.Where(a => !used.Contains(SiteRuleName(a))).ToList())
            {
                _CephSiteRules.Remove(argument);
                output.Add($"removed={SiteRuleName(argument)}");
            }

            output.Add("prune=done");
            return new FakeShellAnswer(0, output);
        }
    }

    private int PgNum(string pool, int initial) => _CephPgNums.GetValueOrDefault(pool, initial);

    /// <summary>GET /nodes/{node}/ceph/osd: CRUSH tree (default root, one host per node, 4 SSD OSDs per host) and osd dump flags.</summary>
    internal Dictionary<string, object?> CephOsdTree(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var osds = CephOsds();
            // A host enters the CRUSH tree with its first OSD (Ceph set up through the API).
            var hosts = _Nodes.Select((n, index) => (Node: n, Index: index)).Where(h => ScenarioCeph || osds.Any(o => o.NodeIndex == h.Index))
                .Select(h => new Dictionary<string, object?>
                {
                    ["id"] = -(2 * h.Index) - 3, ["name"] = h.Node.Name, ["type"] = "host", ["leaf"] = 0, ["version"] = CephVersion(h.Index),
                    ["children"] = osds.Where(o => o.NodeIndex == h.Index).Select(o => CephOsdNode(o, CephVersion(o.NodeIndex))).ToList()
                }).ToList();
            // Hosts placed in their site (datacenter bucket), in their zone if they have one (room bucket under the site), the others
            // directly under the root.
            var under = hosts.Where(h => !_CephSites.ContainsKey((string)h["name"]!)).ToList();
            var bucket = -100;
            foreach (var site in _CephSites.Values.Select(p => p.Site).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var inSite = hosts.Where(h => _CephSites.TryGetValue((string)h["name"]!, out var p) && p.Site == site).ToList();
                var children = inSite.Where(h => _CephSites[(string)h["name"]!].Zone is null).ToList();
                foreach (var zone in inSite.Select(h => _CephSites[(string)h["name"]!].Zone).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    children.Add(new Dictionary<string, object?>
                    {
                        ["id"] = bucket--, ["name"] = zone, ["type"] = "room", ["leaf"] = 0,
                        ["children"] = inSite.Where(h => _CephSites[(string)h["name"]!].Zone == zone).ToList()
                    });
                }

                under.Add(new Dictionary<string, object?> { ["id"] = bucket--, ["name"] = site, ["type"] = "datacenter", ["leaf"] = 0, ["children"] = children });
            }
            return new Dictionary<string, object?>
            {
                ["root"] = new Dictionary<string, object?>
                {
                    ["leaf"] = 0,
                    ["children"] = new List<Dictionary<string, object?>>
                    {
                        new() { ["id"] = -1, ["name"] = "default", ["type"] = "root", ["leaf"] = 0, ["children"] = under }
                    }
                },
                ["flags"] = string.Join(',', CephFlagsInOrder().Concat(_CephPermanentFlags))
            };
        }
    }

    /// <summary>GET /cluster/ceph/flags: all the settable flags, value 1 if set.</summary>
    internal List<Dictionary<string, object?>> CephFlags()
    {
        lock (_Lock)
        {
            EnsureCeph();
            return _CephFlagList.Select(f => new Dictionary<string, object?>
            {
                ["name"] = f.Name, ["description"] = f.Description, ["value"] = _CephFlags.Contains(f.Name) ? 1 : 0
            }).ToList();
        }
    }

    /// <summary>GET /nodes/{node}/ceph/crush: decompiled CRUSH map (crushtool -d), rules replicated_rule and replicated_ssd.</summary>
    internal string CephCrushMap(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureCeph(node);
            var osds = CephOsds();
            var map = new StringBuilder();
            map.Append("# begin crush map\ntunable choose_local_tries 0\ntunable choose_local_fallback_tries 0\ntunable choose_total_tries 50\n")
                .Append("tunable chooseleaf_descend_once 1\ntunable chooseleaf_vary_r 1\ntunable chooseleaf_stable 1\ntunable straw_calc_version 1\n")
                .Append("tunable allowed_bucket_algs 54\n\n# devices\n");
            foreach (var osd in osds)
                map.Append(CultureInfo.InvariantCulture, $"device {osd.Id} osd.{osd.Id} class ssd\n");
            map.Append("\n# types\ntype 0 osd\ntype 1 host\ntype 2 chassis\ntype 3 rack\ntype 4 row\ntype 5 pdu\ntype 6 pod\ntype 7 room\n")
                .Append("type 8 datacenter\ntype 9 zone\ntype 10 region\ntype 11 root\n\n# buckets\n");
            static double Weight(IEnumerable<FakeCephOsd> of) => of.Sum(o => o.Size) / (double)CephTib;
            for (var i = 0; i < _Nodes.Count; i++)
            {
                var own = osds.Where(o => o.NodeIndex == i).ToList();
                map.Append(CultureInfo.InvariantCulture, $"host {_Nodes[i].Name} {{\n\tid {-(2 * i) - 3}\t\t# do not change unnecessarily\n")
                    .Append(CultureInfo.InvariantCulture, $"\tid {-(2 * i) - 4} class ssd\t\t# do not change unnecessarily\n")
                    .Append(CultureInfo.InvariantCulture, $"\t# weight {Weight(own):0.00000}\n\talg straw2\n\thash 0\t# rjenkins1\n");
                foreach (var osd in own)
                    map.Append(CultureInfo.InvariantCulture, $"\titem osd.{osd.Id} weight {Weight([osd]):0.00000}\n");
                map.Append("}\n");
            }

            map.Append("root default {\n\tid -1\t\t# do not change unnecessarily\n\tid -2 class ssd\t\t# do not change unnecessarily\n")
                .Append(CultureInfo.InvariantCulture, $"\t# weight {Weight(osds):0.00000}\n\talg straw2\n\thash 0\t# rjenkins1\n");
            for (var i = 0; i < _Nodes.Count; i++)
                map.Append(CultureInfo.InvariantCulture, $"\titem {_Nodes[i].Name} weight {Weight(osds.Where(o => o.NodeIndex == i)):0.00000}\n");
            map.Append("}\n\n# rules\n");
            if (BaseRuleKept("replicated_rule"))
                map.Append("rule replicated_rule {\n\tid 0\n\ttype replicated\n\tstep take default\n\tstep chooseleaf firstn 0 type host\n\tstep emit\n}\n");
            if (BaseRuleKept("replicated_ssd"))
                map.Append("rule replicated_ssd {\n\tid 1\n\ttype replicated\n\tstep take default class ssd\n\tstep chooseleaf firstn 0 type host\n\tstep emit\n}\n");
            if (Options.CephZones is not null && BaseRuleKept(ZoneRule))
                map.Append(CultureInfo.InvariantCulture, $"rule {ZoneRule} {{\n\tid {ZoneRuleId}\n\ttype replicated\n\tstep take default\n\tstep chooseleaf firstn 0 type room\n\tstep emit\n}}\n");
            AppendCustomRules(map);
            foreach (var (argument, id) in _CephSiteRules)
            {
                var (kind, deviceClass) = argument.Split('_', 2) is [var k, var c] ? (k, c) : (argument, null);
                var steps = kind switch
                {
                    "h" => "\tstep chooseleaf firstn 0 type host\n",
                    "1" => "\tstep chooseleaf firstn 0 type datacenter\n",
                    "2z" => "\tstep choose firstn 0 type datacenter\n\tstep chooseleaf firstn 2 type room\n",
                    _ => "\tstep choose firstn 0 type datacenter\n\tstep chooseleaf firstn 2 type host\n"
                };
                var take = deviceClass is null ? "default" : $"default class {deviceClass}";
                map.Append(CultureInfo.InvariantCulture,
                    $"rule {SiteRuleName(argument)} {{\n\tid {id}\n\ttype replicated\n\tstep take {take}\n{steps}\tstep emit\n}}\n");
            }

            map.Append("\n# end crush map\n");
            return map.ToString();
        }
    }

    /// <summary>
    ///     The second fake cluster (seed 2) has no Ceph, like a cluster on local or NFS storage; in the presentable demo, the clients'
    ///     cluster has a healthy Ceph (HEALTH_OK), next to the Paris one in warning.
    /// </summary>
    private void EnsureCeph(string? node = null)
    {
        if (ScenarioCeph)
            return;
        // Cluster without Ceph at the start: what Proxmox answers at each step of its setup (Configure Ceph tool).
        if (node is null ? _CephBuild.Installed.Count == 0 : !_CephBuild.Installed.Contains(node))
            throw new FakePveException(500, "binary not installed: /usr/bin/ceph-mon");
        if (!_CephBuild.Initialized)
            throw new FakePveException(500, "pveceph configuration not initialized - missing '/etc/pve/ceph.conf'");
        if (_CephBuild.Monitors.Count == 0)
            throw new FakePveException(500, "ceph not fully configured - missing '/etc/pve/priv/ceph.client.admin.keyring'");
    }

    /// <summary>
    ///     OSDs of the cluster (called under lock): 4 per node in the scenario, those created through the API otherwise; stopped if the node is offline or
    ///     the OSD stopped (POST …/ceph/stop); an incident (<see cref="FakeCephIncident" />) stops or takes out the first ones.
    /// </summary>
    private List<FakeCephOsd> CephOsds()
    {
        var incident = CephIncident();
        return CephOsdDefs().Where(d => _Nodes.Any(n => n.Name == d.Node)).OrderBy(d => d.Id).Select(d =>
        {
            var index = _Nodes.FindIndex(n => n.Name == d.Node);
            return new FakeCephOsd(d.Id, index, d.Node, _Nodes[index].Online && d.Id >= (incident?.OsdsDown ?? 0) && !d.Stopped,
                d.Id >= Math.Max(incident?.OsdsOut ?? 0, Options.CephOsdsOut) && !d.Out,
                d.Scenario ? (long)(CephOsdUsed * _CephOsdFill[d.Id % _CephOsdFill.Length]) : d.Size / 50, d.Size, d.Dev, d.Class);
        }).ToList();
    }

    /// <summary>Health checks of the scenario, plus those that follow from the state (node offline, flags set).</summary>
    private List<FakeCephCheck> CephChecks(List<FakeCephOsd> osds)
    {
        var checks = new List<FakeCephCheck>();
        var flags = CephFlagsInOrder().ToList();
        if (flags.Count > 0)
            checks.Add(new FakeCephCheck("OSDMAP_FLAGS", "HEALTH_WARN", $"{string.Join(',', flags)} flag(s) set", flags.Count, []));

        // Recent crashes not yet archived ("Clean up the alerts", FakePveState.CephCrash).
        if (CephCrashCheck() is { } crashCheck)
            checks.Add(crashCheck);
        // BlueStore slow operations (FAKEPVE_CEPH_SLOWOPS, FAKEPVE_CEPH_SLOW_ACTIVE; "Clean up the alerts", FakePveState.CephSlowOps).
        checks.AddRange(CephSlowOpsChecks(osds));

        var down = osds.Where(o => !o.Up).ToList();
        if (down.Count > 0)
        {
            // A host is only "down" if all its OSDs are (incident on one OSD: only OSD_DOWN).
            var hosts = down.GroupBy(o => o.Node, StringComparer.Ordinal).Where(g => g.Count() == osds.Count(o => o.Node == g.Key)).Select(g => g.Key).ToList();
            checks.Add(new FakeCephCheck("OSD_DOWN", "HEALTH_WARN", $"{down.Count} osds down", down.Count,
                down.Select(o => $"osd.{o.Id} (root=default,host={o.Node}) is down").ToList()));
            if (hosts.Count > 0)
            {
                var hostOsds = osds.Count(o => hosts.Contains(o.Node));
                checks.Add(new FakeCephCheck("OSD_HOST_DOWN", "HEALTH_WARN", $"{hosts.Count} host ({hostOsds} osds) down", hosts.Count,
                    hosts.Select(h => $"host {h} (root=default) ({osds.Count(o => o.Node == h)} osds) is down").ToList()));
            }
        }

        var monNodes = CephMonNodes();
        var mons = monNodes.Select((n, rank) => (Node: n, Rank: rank)).Where(m => !m.Node.Online || _CephMonsOut.Contains(m.Node.Name)).ToList();
        if (mons.Count > 0)
        {
            checks.Add(new FakeCephCheck("MON_DOWN", "HEALTH_WARN",
                $"{mons.Count}/{monNodes.Count} mons down, quorum {string.Join(',', monNodes.Where(n => n.Online && !_CephMonsOut.Contains(n.Name)).Select(n => n.Name))}", mons.Count,
                mons.Select(m => $"mon.{m.Node.Name} (rank {m.Rank}) addr [v2:{m.Node.Ip}:3300/0,v1:{m.Node.Ip}:6789/0] is down (out of quorum)").ToList()));
        }

        // Almost full disk of a monitor (FAKEPVE_CEPH_MON_DISK_LOW): raised until the node's "sys-clean" (Health "Free the monitor disk").
        if (Options.CephMonDiskLow is { } low && monNodes.Any(n => n.Name == low) && (!SysCleaned(low) || TakeMonDiskLag()))
            checks.Add(new FakeCephCheck("MON_DISK_LOW", "HEALTH_WARN", $"mon {low} is low on available space", 1, [$"mon.{low} has 22% avail"]));

        var count = osds.Count;
        var incident = CephIncident();
        // Degraded PGs: node offline (its OSDs are missing), incident (OSDs out of service), or recovery in progress (scenario, node
        // coming back: FakePveState.Maintenance).
        if (_Nodes.All(n => n.Online) && incident is { } current && current.PgsDegraded + current.PgsInactive + current.DegradedObjects > 0)
        {
            var pgs = current.PgsDegraded + current.PgsInactive;
            checks.Add(new FakeCephCheck("PG_DEGRADED", "HEALTH_WARN",
                string.Create(CultureInfo.InvariantCulture,
                    $"Degraded data redundancy: {current.DegradedObjects}/{CephObjectCopies} objects degraded ({current.DegradedObjects * 100.0 / CephObjectCopies:0.000}%), {pgs} pgs degraded, {pgs} pgs undersized"),
                pgs, [$"pg 3.1a is stuck undersized for 61s, current state active+undersized+degraded, last acting [{5 % count},{9 % count}]"]));
            if (current.PgsInactive > 0)
            {
                checks.Add(new FakeCephCheck("PG_AVAILABILITY", "HEALTH_WARN", $"Reduced data availability: {current.PgsInactive} pgs inactive", current.PgsInactive,
                    [$"pg 3.1c is stuck inactive for 64s, current state undersized+degraded+peered, last acting [{9 % count}]"]));
            }

            if (current.MisplacedObjects > 0)
            {
                checks.Add(new FakeCephCheck("OBJECT_MISPLACED", "HEALTH_WARN",
                    string.Create(CultureInfo.InvariantCulture,
                        $"{current.MisplacedObjects}/{CephObjectCopies} objects misplaced ({current.MisplacedObjects * 100.0 / CephObjectCopies:0.000}%)"), 1, []));
            }

            if (current.UnfoundObjects > 0)
            {
                checks.Add(new FakeCephCheck("OBJECT_UNFOUND", "HEALTH_WARN",
                    string.Create(CultureInfo.InvariantCulture,
                        $"{current.UnfoundObjects}/{CephObjects} objects unfound ({current.UnfoundObjects * 100.0 / CephObjects:0.000}%)"), 1,
                    [$"pg 3.1c has {current.UnfoundObjects} unfound objects"]));
            }
        }
        else if (down.Count > 0 && ScenarioCeph)
        {
            checks.Add(new FakeCephCheck("PG_DEGRADED", "HEALTH_WARN",
                $"Degraded data redundancy: 1161744/3485232 objects degraded (33.333%), {CephUndersizedPgs} pgs degraded, {CephUndersizedPgs} pgs undersized",
                CephUndersizedPgs, [$"pg 3.1a is stuck undersized for 61s, current state active+undersized+degraded, last acting [{2 % count},{10 % count}]"]));
        }
        else if (ScenarioCeph && CephRecovering())
        {
            checks.Add(new FakeCephCheck("PG_DEGRADED", "HEALTH_WARN",
                "Degraded data redundancy: 1873/3485232 objects degraded (0.054%), 3 pgs degraded", 3,
            [
                $"pg 3.1a is active+recovering+degraded, acting [{7 % count},{2 % count},{10 % count}]",
                $"pg 3.0f is active+recovering+degraded, acting [{10 % count},{5 % count},{1 % count}]",
                $"pg 3.12 is active+recovery_wait+degraded, acting [{2 % count},{9 % count},{4 % count}]"
            ]));
        }

        // Ceph set up through the API: what it still lacks (manager, three OSDs for the default replication).
        if (!ScenarioCeph)
        {
            if (_CephBuild.Managers.Count == 0)
                checks.Add(new FakeCephCheck("MGR_DOWN", "HEALTH_WARN", "no active mgr", 1, []));
            if (osds.Count < 3)
                checks.Add(new FakeCephCheck("TOO_FEW_OSDS", "HEALTH_WARN", $"OSD count {osds.Count} < osd_pool_default_size 3", 1, []));
            return checks;
        }

        // Scenario of the first fake cluster: too few PGs on ceph-bulk, an OSD that crashed yesterday (alert muted).
        if (Options.Seed != 1)
            return checks;
        checks.Add(new FakeCephCheck("POOL_TOO_FEW_PGS", "HEALTH_WARN", "1 pools have too few placement groups", 1,
            ["Pool ceph-bulk has 32 placement groups, should have 256"]));
        // With crashes set (FAKEPVE_CEPH_CRASH, tests), they are the ones raising the alert, not yesterday's mute.
        if (checks.Any(c => c.Code == "RECENT_CRASH") || Options.CephCrashes > 0)
            return checks;
        var crashed = osds[Math.Min(5, count - 1)];
        var crashTime = DateTimeOffset.UtcNow.AddDays(-1).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        checks.Add(new FakeCephCheck("RECENT_CRASH", "HEALTH_WARN", "1 daemons have recently crashed", 1,
            [$"osd.{crashed.Id} crashed on host {crashed.Node} at {crashTime}"], Muted: true));
        return checks;
    }

    private IEnumerable<string> CephFlagsInOrder() => _CephFlagList.Select(f => f.Name).Where(_CephFlags.Contains);

    /// <summary>mon dump (added back to the status by Proxmox since Octopus): one monitor per node.</summary>
    private Dictionary<string, object?> CephMonDump(List<int> quorum) => new()
    {
        ["epoch"] = 3, ["fsid"] = CephFsid, ["modified"] = "2025-11-04T09:20:31.183421Z", ["created"] = "2023-06-02T14:01:17.651283Z",
        ["min_mon_release"] = 19, ["min_mon_release_name"] = "squid", ["election_strategy"] = 1, ["disallowed_leaders: "] = "",
        ["stretch_mode"] = false, ["tiebreaker_mon"] = "", ["removed_ranks: "] = "",
        ["features"] = new Dictionary<string, object?> { ["persistent"] = _CephMonFeatures, ["optional"] = new List<string>() },
        ["mons"] = CephMonNodes().Select((n, rank) => new Dictionary<string, object?>
        {
            ["rank"] = rank, ["name"] = n.Name,
            ["public_addrs"] = new Dictionary<string, object?>
            {
                ["addrvec"] = new List<Dictionary<string, object?>>
                {
                    new() { ["type"] = "v2", ["addr"] = $"{n.Ip}:3300", ["nonce"] = 0 },
                    new() { ["type"] = "v1", ["addr"] = $"{n.Ip}:6789", ["nonce"] = 0 }
                }
            },
            ["addr"] = $"{n.Ip}:6789/0", ["public_addr"] = $"{n.Ip}:6789/0", ["priority"] = 0, ["weight"] = 0, ["crush_location"] = "{}"
        }).ToList(),
        ["quorum"] = quorum
    };

    /// <summary>mgr dump: active MGR on the first online node, the others on standby.</summary>
    private static Dictionary<string, object?> CephMgrDump(List<FakeNode> online) => new()
    {
        ["epoch"] = 51, ["flags"] = 0, ["active_gid"] = 24113, ["active_name"] = online.FirstOrDefault()?.Name ?? "",
        ["active_addr"] = online.Count > 0 ? $"{online[0].Ip}:6801/2215" : "", ["active_change"] = "2026-09-28T07:41:12.418237+0000",
        ["active_mgr_features"] = 4540701547738038271L, ["available"] = online.Count > 0,
        ["standbys"] = online.Skip(1).Select((n, i) => new Dictionary<string, object?>
        {
            ["gid"] = 24125 + i, ["name"] = n.Name, ["mgr_features"] = 4540701547738038271L, ["available_modules"] = new List<object>()
        }).ToList(),
        ["modules"] = _CephMgrModules, ["available_modules"] = new List<object>(), ["services"] = new Dictionary<string, object?>()
    };

    /// <summary>The first node has not received the Ceph update yet (see its pending apt packages); the other clusters are up to date.</summary>
    private string CephVersion(int nodeIndex) => Options.Seed == 1 && nodeIndex == 0 && !CephNodeAligned(nodeIndex) ? "19.2.2" : "19.2.3";

    private static Dictionary<string, object?> CephOsdNode(FakeCephOsd osd, string version)
    {
        // The OSD that crashed yesterday responds more slowly.
        var latency = osd.Id == 5 ? 9 : osd.Id % 3;
        return new Dictionary<string, object?>
        {
            ["id"] = osd.Id, ["name"] = $"osd.{osd.Id}", ["type"] = "osd", ["host"] = osd.Node, ["leaf"] = 1, ["status"] = osd.Up ? "up" : "down",
            ["in"] = osd.In ? 1 : 0, ["device_class"] = osd.Class, ["crush_weight"] = osd.Size / (double)CephTib, ["reweight"] = 1, ["pgs"] = 39 + (osd.Id % 3),
            ["total_space"] = osd.Size, ["bytes_used"] = osd.Used, ["percent_used"] = osd.Used * 100.0 / osd.Size,
            ["commit_latency_ms"] = latency, ["apply_latency_ms"] = latency, ["osdtype"] = "bluestore", ["blfsdev"] = osd.Dev,
            ["ceph_version"] = $"ceph version {version} (a8f3c9e2b1d4) squid (stable)", ["ceph_version_short"] = version
        };
    }

    private static Dictionary<string, object?> CephPool(int id, string name, int pgNum, int pgNumFinal, string mode, int ruleId, string rule, long used,
        long available, double? ratio, string application, int size = 3, int minSize = 2) => new()
    {
        ["pool"] = id, ["pool_name"] = name, ["type"] = "replicated", ["size"] = size, ["min_size"] = minSize, ["pg_num"] = pgNum, ["pg_num_min"] = null,
        ["pg_num_final"] = pgNumFinal, ["pg_autoscale_mode"] = mode, ["crush_rule"] = ruleId, ["crush_rule_name"] = rule, ["bytes_used"] = used,
        ["percent_used"] = used / (double)(used + available), ["target_size"] = null, ["target_size_ratio"] = ratio,
        ["autoscale_status"] = new Dictionary<string, object?>
        {
            ["pool_id"] = id, ["pool_name"] = name, ["crush_root_id"] = ruleId == 0 ? -1 : -2, ["pg_autoscale_mode"] = mode, ["pg_num_target"] = pgNum,
            ["logical_used"] = used / 3, ["target_bytes"] = 0, ["raw_used_rate"] = 3.0, ["pg_num_final"] = pgNumFinal, ["would_adjust"] = pgNumFinal != pgNum,
            ["target_ratio"] = ratio ?? 0.0, ["bias"] = 1.0, ["bulk"] = false
        },
        ["application_metadata"] = new Dictionary<string, object?> { [application] = new Dictionary<string, object?>() }
    };

    private sealed record FakeCephOsd(int Id, int NodeIndex, string Node, bool Up, bool In, long Used, long Size, string Dev, string Class = "ssd");

    private sealed record FakeCephCheck(string Code, string Severity, string Message, int Count, List<string> Detail, bool Muted = false);
}

/// <summary>Ceph routes of the fake Proxmox: reads, and the pg_num of a pool (Ceph and PG report).</summary>
internal static class FakePveCephApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/ceph/status", (string node) => FakePveApp.Data(state.Audited("/", () => state.CephStatus(node))));
        api.MapGet("/nodes/{node}/ceph/pool", (string node) => FakePveApp.Data(state.Audited("/", () => state.CephPools(node))));
        api.MapGet("/nodes/{node}/ceph/osd", (string node) => FakePveApp.Data(state.Audited("/", () => state.CephOsdTree(node))));
        api.MapGet("/nodes/{node}/ceph/crush", (string node) => FakePveApp.Data(state.Audited("/", () => state.CephCrushMap(node))));
        api.MapGet("/cluster/ceph/flags", () => FakePveApp.Data(state.CephFlags()));
        api.MapPut("/nodes/{node}/ceph/pool/{name}", async (string node, string name, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            // "Edit the pool": copies, minimum, target ratio and autoscaler together (FakePveState.CephDestroy).
            if (form.ContainsKey("target_size_ratio") || (form.ContainsKey("pg_autoscale_mode") && (form.ContainsKey("size") || form.ContainsKey("min_size"))))
                return FakePveApp.Data(state.EditCephPool(node, name, form));
            return FakePveApp.Data(state.SetCephPool(node, name, form.GetValueOrDefault("pg_num"), form.GetValueOrDefault("crush_rule"),
                form.GetValueOrDefault("size"), form.GetValueOrDefault("min_size"), form.GetValueOrDefault("pg_autoscale_mode")));
        });
    }
}
