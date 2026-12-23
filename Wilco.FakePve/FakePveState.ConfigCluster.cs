using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Cluster configuration written from a datacenter page, in the real format: HA groups (PVE 8, POST / PUT / DELETE
///     /cluster/ha/groups), affinity rules (PVE 9, /cluster/ha/rules; FAKEPVE_HA_RULES=1: groups are "migrated", reading them
///     fails as on a PVE 9), failback of an HA resource, scheduled backups (POST / PUT / DELETE /cluster/backup) and the
///     "migration" and "bwlimit" options of /cluster/options.
/// </summary>
public sealed partial class FakePveState
{
    private const string GroupsMigrated = "cannot index groups: ha groups have been migrated to rules";

    /// <summary>Created HA groups (besides "prod"), by name.</summary>
    private readonly Dictionary<string, Dictionary<string, object?>> _HaGroupsCreated = new(StringComparer.Ordinal);

    /// <summary>Rewritten priorities of the "prod" group (PUT nodes=pve1:2,…); empty: the initial ones.</summary>
    private readonly Dictionary<string, int> _ProdPriorities = new(StringComparer.Ordinal);

    private int _ProdRestricted;
    private int _ProdNofailback;

    /// <summary>HA rules (PVE 9), by name.</summary>
    private readonly Dictionary<string, Dictionary<string, object?>> _HaRules = new(StringComparer.Ordinal);

    /// <summary>Scheduled backups created or modified, by identifier (the nightly one enters it on its first modification).</summary>
    private readonly Dictionary<string, Dictionary<string, object?>> _BackupStore = new(StringComparer.Ordinal);

    /// <summary>The initial nightly backup has been modified (it then lives in <see cref="_BackupStore" />) or deleted.</summary>
    private bool _NightlyTouched;

    /// <summary>Options of cluster/options (datacenter.cfg) as written, key by key; absent: never set (Proxmox default).</summary>
    private readonly Dictionary<string, string> _ClusterOptions = new(StringComparer.Ordinal) { ["keyboard"] = "fr", ["console"] = "html5" };


    // ------------------------------------------------------------------ HA

    /// <summary>"prod" group (unless deleted) then the created groups; refused in PVE 9 mode.</summary>
    private List<Dictionary<string, object?>> HaGroupList()
    {
        if (Options.HaRules)
            throw new FakePveException(500, GroupsMigrated);
        var groups = new List<Dictionary<string, object?>>();
        if (!_HaGroupDeleted)
        {
            var nodes = string.Join(',', _Nodes.Select((n, i) => (n, i)).Where(x => !_HaGroupLeft.Contains(x.n.Name))
                .Select(x => $"{x.n.Name}:{(_ProdPriorities.TryGetValue(x.n.Name, out var p) ? p : x.i == _Nodes.Count - 1 ? 2 : 1)}"));
            groups.Add(new Dictionary<string, object?>
            {
                ["group"] = "prod", ["type"] = "group", ["nodes"] = nodes, ["restricted"] = _ProdRestricted, ["nofailback"] = _ProdNofailback
            });
        }

        groups.AddRange(_HaGroupsCreated.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new Dictionary<string, object?>(g.Value)));
        return groups;
    }

    /// <summary>POST /cluster/ha/groups (creation) or PUT /cluster/ha/groups/{group}: nodes, restricted, nofailback, comment.</summary>
    internal void SetHaGroup(string group, IReadOnlyDictionary<string, string> form, bool create)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Console");
            if (Options.HaRules)
                throw new FakePveException(500, GroupsMigrated);
            var isProd = group == "prod" && !_HaGroupDeleted;
            if (create && (isProd || _HaGroupsCreated.ContainsKey(group)))
                throw new FakePveException(500, $"create ha group failed: group '{group}' already defined");
            if (isProd)
            {
                if (form.GetValueOrDefault("nodes") is { } prodNodes)
                {
                    UpdateHaGroup(group, prodNodes);
                    _ProdPriorities.Clear();
                    foreach (var (node, priority) in ParseHaNodes(prodNodes))
                        _ProdPriorities[node] = priority;
                }

                _ProdRestricted = Flag01(form, "restricted") ?? _ProdRestricted;
                _ProdNofailback = Flag01(form, "nofailback") ?? _ProdNofailback;
                return;
            }

            if (create)
            {
                var nodes = form.GetValueOrDefault("nodes") ?? throw FakePveException.Param("nodes", "property is missing");
                CheckHaNodes(nodes);
                _HaGroupsCreated[group] = new Dictionary<string, object?>
                {
                    ["group"] = group, ["type"] = "group", ["nodes"] = nodes, ["restricted"] = Flag01(form, "restricted") ?? 0,
                    ["nofailback"] = Flag01(form, "nofailback") ?? 0
                };
                return;
            }

            if (!_HaGroupsCreated.TryGetValue(group, out var existing))
                throw new FakePveException(500, $"no such ha group '{group}'");
            if (form.GetValueOrDefault("nodes") is { } updated)
            {
                CheckHaNodes(updated);
                existing["nodes"] = updated;
            }

            existing["restricted"] = Flag01(form, "restricted") ?? existing["restricted"];
            existing["nofailback"] = Flag01(form, "nofailback") ?? existing["nofailback"];
        }
    }

    /// <summary>DELETE /cluster/ha/groups/{group}: a created group, or "prod".</summary>
    internal void RemoveHaGroup(string group)
    {
        lock (_Lock)
        {
            if (Options.HaRules)
                throw new FakePveException(500, GroupsMigrated);
            if (_HaGroupsCreated.Remove(group))
                return;
            DeleteHaGroup(group);
        }
    }

    /// <summary>GET /cluster/ha/rules.</summary>
    internal List<Dictionary<string, object?>> HaRuleList()
    {
        lock (_Lock)
            return _HaRules.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new Dictionary<string, object?>(r.Value)).ToList();
    }

    /// <summary>POST /cluster/ha/rules (rule, type, nodes, strict, resources) or PUT /cluster/ha/rules/{rule} (type required).</summary>
    internal void SetHaRule(string rule, IReadOnlyDictionary<string, string> form, bool create)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Console");
            var type = form.GetValueOrDefault("type") ?? throw FakePveException.Param("type", "property is missing");
            if (type is not ("node-affinity" or "resource-affinity"))
                throw FakePveException.Param("type", $"value '{type}' does not have a value in the enumeration");
            if (create && _HaRules.ContainsKey(rule))
                throw new FakePveException(500, $"create ha rule failed: rule '{rule}' already defined");
            if (!create && !_HaRules.ContainsKey(rule))
                throw new FakePveException(500, $"no such ha rule '{rule}'");
            var entry = create ? new Dictionary<string, object?> { ["rule"] = rule, ["type"] = type } : _HaRules[rule];
            if (form.GetValueOrDefault("nodes") is { } nodes)
            {
                CheckHaNodes(nodes);
                entry["nodes"] = nodes;
            }

            if (form.GetValueOrDefault("resources") is { } resources)
            {
                var unknown = resources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(sid => _Ha.All(h => h.Sid != sid));
                if (unknown is not null)
                    throw new FakePveException(500, $"HA resource '{unknown}' does not exist");
                entry["resources"] = resources;
            }

            if (Flag01(form, "strict") is { } strict)
                entry["strict"] = strict;
            // Rule between resources (PVE 9): "positive" (together) or "negative" (apart).
            if (form.GetValueOrDefault("affinity") is { } affinity)
            {
                if (affinity is not ("positive" or "negative"))
                    throw FakePveException.Param("affinity", $"value '{affinity}' does not have a value in the enumeration");
                entry["affinity"] = affinity;
            }

            if (form.GetValueOrDefault("comment") is { } comment)
                entry["comment"] = comment;
            foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                entry.Remove(key);
            if (Flag01(form, "disable") is { } disable)
                entry["disable"] = disable;
            if (create && !entry.ContainsKey("resources"))
                throw FakePveException.Param("resources", "property is missing");
            _HaRules[rule] = entry;
        }
    }

    /// <summary>DELETE /cluster/ha/rules/{rule}.</summary>
    internal void RemoveHaRule(string rule)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Console");
            if (!_HaRules.Remove(rule))
                throw new FakePveException(500, $"no such ha rule '{rule}'");
        }
    }

    /// <summary>PUT /cluster/ha/resources/{sid} failback=0|1 (PVE 9).</summary>
    internal void SetHaFailback(string sid, string? failback)
    {
        if (failback is null)
            return;
        lock (_Lock)
        {
            var existing = _Ha.FirstOrDefault(h => h.Sid == sid) ?? throw new FakePveException(500, $"no such resource '{sid}'");
            existing.Failback = failback == "0" ? 0 : 1;
        }
    }

    private void CheckHaNodes(string nodes)
    {
        foreach (var (node, _) in ParseHaNodes(nodes))
        {
            if (_Nodes.All(n => n.Name != node))
                throw FakePveException.Param("nodes", $"unknown node '{node}'");
        }
    }

    private static IEnumerable<(string Node, int Priority)> ParseHaNodes(string nodes) =>
        nodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(e => e.Split(':', 2))
            .Select(p => (p[0], p.Length == 2 && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) ? priority : 0));

    private static int? Flag01(IReadOnlyDictionary<string, string> form, string key) =>
        form.GetValueOrDefault(key) switch
        {
            null => null,
            "1" or "true" => 1,
            "0" or "false" => 0,
            var other => throw FakePveException.Param($"{key}", $"type check ('boolean') failed - got '{other}'")
        };

    // ------------------------------------------------------------------ Scheduled backups

    /// <summary>Backups created or modified, with their next run ("next-run"), like GET /cluster/backup.</summary>
    private IEnumerable<Dictionary<string, object?>> StoredBackupJobs() =>
        _BackupStore.OrderBy(j => j.Key, StringComparer.Ordinal).Select(j => new Dictionary<string, object?>(j.Value)
        {
            ["next-run"] = NextRun(j.Value.GetValueOrDefault("schedule") as string, DateTimeOffset.UtcNow).ToUnixTimeSeconds()
        });

    /// <summary>
    ///     Next run of a simple schedule ("01:00", "sat 01:10", "mon..fri 21:00", "mon,wed 02:00"), local time; another
    ///     schedule: in 6 h (before: always in 6 h, "next: Fri. at 06:07" for a Saturday job).
    /// </summary>
    public static DateTimeOffset NextRun(string? schedule, DateTimeOffset now)
    {
        string[] names = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
        var parts = (schedule ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var time = parts.LastOrDefault() ?? "";
        if (parts.Length is < 1 or > 2 || !TimeOnly.TryParseExact(time, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            return now.AddHours(6);
        var days = new HashSet<int>();
        if (parts.Length == 1)
            days.UnionWith(Enumerable.Range(0, 7));
        else
            foreach (var item in parts[0].Split(','))
            {
                var range = item.Split("..");
                var (from, to) = (Array.IndexOf(names, range[0]), Array.IndexOf(names, range[^1]));
                if (from < 0 || to < 0)
                    return now.AddHours(6);
                for (var d = from; ; d = (d + 1) % 7)
                {
                    days.Add(d);
                    if (d == to)
                        break;
                }
            }

        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local);
        for (var i = 0; i <= 7; i++)
        {
            var day = local.Date.AddDays(i);
            var candidate = day.Add(at.ToTimeSpan());
            var offset = TimeZoneInfo.Local.GetUtcOffset(candidate);
            var when = new DateTimeOffset(candidate, offset);
            if (days.Contains((int)day.DayOfWeek) && when > now)
                return when;
        }

        return now.AddHours(6);
    }

    /// <summary>POST /cluster/backup (id, schedule, storage, …) or PUT /cluster/backup/{id} ("delete" removes properties).</summary>
    internal void SetBackupJob(string? id, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Modify");
            // Parameters checked before anything, like Proxmox: a refusal leaves no half-created backup.
            if (form.GetValueOrDefault("storage") is { } storage && _Storages.All(s => s.Id != storage))
                throw FakePveException.Param("storage", $"storage '{storage}' does not exist");
            var create = id is null;
            if (create)
            {
                id = form.GetValueOrDefault("id") is { Length: > 0 } given ? given : $"backup-{Guid.NewGuid().ToString("N")[..8]}-{Guid.NewGuid().ToString("N")[..4]}";
                if (_BackupStore.ContainsKey(id) || (id == "backup-nightly" && !_NightlyTouched && NightlyJob() is not null))
                    throw new FakePveException(500, $"Job '{id}' already exists");
                if (!form.ContainsKey("schedule") && !form.ContainsKey("starttime"))
                    throw FakePveException.Param("schedule", "property is missing");
                _BackupStore[id] = new Dictionary<string, object?> { ["id"] = id, ["type"] = "vzdump", ["enabled"] = 1 };
            }
            else if (id == "backup-nightly" && !_NightlyTouched)
            {
                var nightly = NightlyJob() ?? throw new FakePveException(500, $"No such job '{id}'");
                _BackupStore[id] = nightly;
                _NightlyTouched = true;
            }

            if (!_BackupStore.TryGetValue(id!, out var job))
                throw new FakePveException(500, $"No such job '{id}'");
            foreach (var (key, value) in form.Where(f => f.Key is not ("id" or "delete" or "digest")))
                job[key] = key is "enabled" or "all" or "repeat-missed" ? Flag01(form, key) : value;
            foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                job.Remove(key);
        }
    }

    /// <summary>DELETE /cluster/backup/{id}.</summary>
    internal void RemoveBackupJob(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed("/", "Sys.Modify");
            if (id == "backup-nightly" && !_NightlyTouched && NightlyJob() is not null)
            {
                _NightlyTouched = true;
                return;
            }

            if (!_BackupStore.Remove(id))
                throw new FakePveException(500, $"No such job '{id}'");
        }
    }

    // ------------------------------------------------------------------ Datacenter options

    /// <summary>Allowed sub-keys of each composite property (datacenter.cfg schema, PVE 9), and the form of their value.</summary>
    private static readonly Dictionary<string, Dictionary<string, Regex>> _OptionFormats = new(StringComparer.Ordinal)
    {
        ["migration"] = new(StringComparer.Ordinal) { ["type"] = Word("secure|insecure"), ["network"] = new(@"^[0-9a-fA-F.:]+/[0-9]{1,3}$") },
        ["bwlimit"] = new(StringComparer.Ordinal)
        {
            ["clone"] = Digits(), ["default"] = Digits(), ["migration"] = Digits(), ["move"] = Digits(), ["restore"] = Digits()
        },
        ["ha"] = new(StringComparer.Ordinal) { ["shutdown_policy"] = Word("freeze|failover|conditional|migrate") },
        ["crs"] = new(StringComparer.Ordinal)
        {
            // PVE 9.1: dynamic mode and automatic rebalancing (threshold and margin in %, duration in HA rounds).
            ["ha"] = Word("basic|static|dynamic"), ["ha-rebalance-on-start"] = Word("0|1"), ["ha-auto-rebalance"] = Word("0|1"),
            ["ha-auto-rebalance-hold-duration"] = Digits(), ["ha-auto-rebalance-margin"] = Percent(), ["ha-auto-rebalance-method"] = Word("bruteforce|topsis"),
            ["ha-auto-rebalance-threshold"] = Percent()
        },
        ["next-id"] = new(StringComparer.Ordinal) { ["lower"] = Digits(), ["upper"] = Digits() },
        ["replication"] = new(StringComparer.Ordinal) { ["type"] = Word("secure|insecure"), ["network"] = new(@"^[0-9a-fA-F.:]+/[0-9]{1,3}$") },
        ["tag-style"] = new(StringComparer.Ordinal)
        {
            ["case-sensitive"] = Word("0|1"), ["color-map"] = new(@"^[A-Za-z0-9_+.\-]+:[0-9A-Fa-f]{6}(?::[0-9A-Fa-f]{6})?(?:;[A-Za-z0-9_+.\-]+:[0-9A-Fa-f]{6}(?::[0-9A-Fa-f]{6})?)*$"),
            ["ordering"] = Word("config|alphabetical"), ["shape"] = Word("full|circle|dense|none")
        },
        ["user-tag-access"] = new(StringComparer.Ordinal) { ["user-allow"] = Word("none|list|existing|free"), ["user-allow-list"] = TagList() }
    };

    /// <summary>Simple options and the form of their value.</summary>
    private static readonly Dictionary<string, Regex> _OptionValues = new(StringComparer.Ordinal)
    {
        ["fencing"] = Word("watchdog|hardware|both"),
        ["registered-tags"] = TagList(),
        ["console"] = Word("applet|vv|html5|xtermjs"),
        ["keyboard"] = Word("da|de|de-ch|en-gb|en-us|es|fi|fr|fr-be|fr-ca|fr-ch|hu|is|it|ja|lt|mk|nl|no|pl|pt|pt-br|sl|sv|tr"),
        ["email_from"] = new(@"^[\w+~-]+(?:\.[\w+~-]+)*@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*$"),
        ["mac_prefix"] = new("^[0-9a-f][02468ace](?::[0-9a-f]{2}){0,2}:?$", RegexOptions.IgnoreCase),
        ["max_workers"] = new("^[1-9][0-9]*$"),
        ["description"] = new(@"^[\s\S]{0,65536}$"),
        ["http_proxy"] = new("^http://.*$")
    };

    /// <summary>Default key of a composite property ("secure" alone means "type=secure").</summary>
    private static readonly Dictionary<string, string> _OptionDefaultKeys = new(StringComparer.Ordinal)
    {
        ["migration"] = "type", ["bwlimit"] = "default", ["ha"] = "shutdown_policy", ["crs"] = "ha", ["next-id"] = "lower", ["tag-style"] = "shape",
        ["user-tag-access"] = "user-allow"
    };

    /// <summary>Raw option, as written ("shutdown_policy=migrate"); null: absent.</summary>
    internal string? ClusterOption(string key)
    {
        lock (_Lock)
            return _ClusterOptions.GetValueOrDefault(key);
    }

    /// <summary>
    ///     Options of GET /cluster/options as Proxmox returns them: composite properties as objects (numbers and 0/1 booleans as numbers,
    ///     tag lists as arrays), "registered-tags" as an array, max_workers as a number.
    /// </summary>
    private void AddConfigOptions(Dictionary<string, object?> options)
    {
        foreach (var (key, value) in _ClusterOptions)
        {
            options[key] = _OptionFormats.ContainsKey(key)
                ? Pairs(value, _OptionDefaultKeys[key]).ToDictionary(p => p.Key, p => OptionValue(p.Key, p.Value), StringComparer.Ordinal)
                : key switch
                {
                    "registered-tags" => value.Split(';', StringSplitOptions.RemoveEmptyEntries),
                    "max_workers" => int.Parse(value, CultureInfo.InvariantCulture),
                    _ => value
                };
        }
    }

    private static object OptionValue(string subKey, string value) =>
        subKey == "user-allow-list" ? value.Split(';', StringSplitOptions.RemoveEmptyEntries)
        : subKey is "color-map" or "network" || !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? value : number;

    /// <summary>PUT /cluster/options: each key checked against the schema (400 otherwise, like Proxmox), then written; "delete" removes them.</summary>
    private void SetConfigOptions(IReadOnlyDictionary<string, string> form)
    {
        var deletes = (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var (key, value) in form.Where(p => p.Key != "delete"))
        {
            if (!OptionValid(key, value))
                throw FakePveException.Param($"{key}", $"invalid format - value '{value}'");
        }

        if (deletes.FirstOrDefault(k => !_OptionFormats.ContainsKey(k) && !_OptionValues.ContainsKey(k)) is { } unknown)
            throw FakePveException.Param("delete", $"invalid format - value '{unknown}'");
        lock (_Lock)
        {
            foreach (var (key, value) in form.Where(p => p.Key != "delete"))
                _ClusterOptions[key] = value;
            foreach (var key in deletes)
                _ClusterOptions.Remove(key);
        }
    }

    private static bool OptionValid(string key, string value)
    {
        if (_OptionValues.TryGetValue(key, out var simple))
            return simple.IsMatch(value);
        if (!_OptionFormats.TryGetValue(key, out var format))
            return false;
        var pairs = Pairs(value, _OptionDefaultKeys[key]).ToList();
        return pairs.Count > 0 && pairs.All(p => format.TryGetValue(p.Key, out var rule) && rule.IsMatch(p.Value))
                               && pairs.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() == pairs.Count
                               && (key != "next-id" || NextIdValid(pairs));
    }

    /// <summary>next-id: lower from 100 to 999,999,999, upper from 100 to 1,000,000,000.</summary>
    private static bool NextIdValid(List<KeyValuePair<string, string>> pairs) =>
        pairs.All(p => long.TryParse(p.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id >= 100
                                                                                                             && id <= (p.Key == "lower" ? 999_999_999 : 1_000_000_000));

    private static Regex Word(string choices) => new($"^(?:{choices})$");

    private static Regex Digits() => new("^[0-9]+$");

    private static Regex Percent() => new("^(?:100|[0-9]{1,2})$");

    private static Regex TagList() => new(@"^[A-Za-z0-9_][A-Za-z0-9_+.\-]*(?:;[A-Za-z0-9_][A-Za-z0-9_+.\-]*)*$");

    private static IEnumerable<KeyValuePair<string, string>> Pairs(string text, string defaultKey) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split('=', 2))
            .Select(p => p.Length == 2 ? new KeyValuePair<string, string>(p[0], p[1]) : new KeyValuePair<string, string>(defaultKey, p[0]));
}

/// <summary>Routes of the cluster configuration (FakePveState.ConfigCluster).</summary>
internal static class FakePveConfigClusterApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/cluster/ha/groups", async (HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.SetHaGroup(form.GetValueOrDefault("group") ?? throw FakePveException.Param("group", "property is missing"),
                form, create: true);
            return FakePveApp.Data(null);
        });
        api.MapGet("/cluster/ha/rules", () => FakePveApp.Data(state.HaRuleList()));
        api.MapPost("/cluster/ha/rules", async (HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.SetHaRule(form.GetValueOrDefault("rule") ?? throw FakePveException.Param("rule", "property is missing"),
                form, create: true);
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/ha/rules/{rule}", async (string rule, HttpRequest request) =>
        {
            state.SetHaRule(rule, await FakePveApp.FormAsync(request), create: false);
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/ha/rules/{rule}", (string rule) =>
        {
            state.RemoveHaRule(rule);
            return FakePveApp.Data(null);
        });
        api.MapPost("/cluster/backup", async (HttpRequest request) =>
        {
            state.SetBackupJob(null, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/backup/{id}", async (string id, HttpRequest request) =>
        {
            state.SetBackupJob(id, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/backup/{id}", (string id) =>
        {
            state.RemoveBackupJob(id);
            return FakePveApp.Data(null);
        });
    }
}
