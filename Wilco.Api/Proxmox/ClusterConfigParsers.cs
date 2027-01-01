using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Cluster configuration (pure core, tested): reading of the scheduled backups (GET /cluster/backup) and of the datacenter options
///     (GET /cluster/options), and forms written to Proxmox (HA groups and rules, scheduled backups, options). The composite
///     properties (prune-backups, migration, bwlimit, tag-style…) arrive as a "key=value,…" string or as an object depending on the version: both are read.
/// </summary>
internal static class ClusterConfigParsers
{
    // ------------------------------------------------------------------ Lecture

    /// <summary>Element of GET /cluster/backup.</summary>
    public static BackupJobDto BackupJob(JsonElement job)
    {
        var all = NodeParsers.Number(job, "all") is 1;
        var pool = NodeParsers.Text(job, "pool");
        var prune = Properties(job, "prune-backups", "keep-all");
        var fleecing = Properties(job, "fleecing", "enabled");
        return new BackupJobDto
        {
            Id = NodeParsers.Text(job, "id") ?? "",
            // Absent : active (comme Proxmox).
            Enabled = NodeParsers.Number(job, "enabled") is not 0,
            // Old format (starttime + dow): its days count, otherwise "every night" would be displayed for a Saturday backup.
            Schedule = NodeParsers.Text(job, "schedule")
                       ?? (NodeParsers.Text(job, "starttime") is { } start ? NodeParsers.Text(job, "dow") is { Length: > 0 } dow ? $"{dow} {start}" : start : null),
            Storage = NodeParsers.Text(job, "storage"),
            // Missing: that of the node (vzdump.conf), kept missing on rewrite.
            Mode = NodeParsers.Text(job, "mode"),
            // "1": old name of lzo (vzdump), refused by the form.
            Compress = NodeParsers.Text(job, "compress") is "1" ? "lzo" : NodeParsers.Text(job, "compress"),
            Selection = all ? BackupSelection.All : pool is not null ? BackupSelection.Pool : BackupSelection.VmIds,
            VmIds = BackupJobRules.ParseIds(NodeParsers.Text(job, "vmid")),
            Excluded = BackupJobRules.ParseIds(NodeParsers.Text(job, "exclude")),
            Pool = pool,
            Node = NodeParsers.Text(job, "node"),
            KeepLast = Keep(prune, "keep-last"),
            KeepDaily = Keep(prune, "keep-daily"),
            KeepWeekly = Keep(prune, "keep-weekly"),
            KeepMonthly = Keep(prune, "keep-monthly"),
            OtherRetention = OtherRetention(prune),
            NotesTemplate = NodeParsers.Text(job, "notes-template"),
            Comment = NodeParsers.Text(job, "comment"),
            FleecingStorage = fleecing.GetValueOrDefault("enabled") is "1" ? fleecing.GetValueOrDefault("storage") ?? "" : null,
            MailTo = NodeParsers.Text(job, "mailto") is { Length: > 0 } mailTo ? mailTo : null,
            NotificationMode = NodeParsers.Text(job, "notification-mode"),
            BwLimitKib = NodeParsers.Number(job, "bwlimit") is { } bw and > 0 ? (long)bw : null,
            RepeatMissed = NodeParsers.Number(job, "repeat-missed") is 1,
            KeepHourly = Keep(prune, "keep-hourly"),
            NextRun = NodeParsers.Number(job, "next-run") is { } next and > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)next) : null
        };
    }

    /// <summary>
    ///     GET /cluster/options (datacenter.cfg): each option of the seven groups; a composite property arrives as a string or an object, a
    ///     tag list as an array or as "a;b", a boolean as 0/1; missing: null (Proxmox default). The node networks are
    ///     added separately.
    /// </summary>
    public static ClusterOptionsDto Options(JsonElement options, bool maskSecrets = true)
    {
        var migration = Properties(options, "migration", "type");
        var bwlimit = Properties(options, "bwlimit", "default");
        var ha = Properties(options, "ha", "shutdown_policy");
        var crs = Properties(options, "crs", "ha");
        var replication = Properties(options, "replication", "network");
        var nextId = Properties(options, "next-id", "lower");
        var tagStyle = Properties(options, "tag-style", "shape");
        var userTags = Properties(options, "user-tag-access", "user-allow");
        return new ClusterOptionsDto
        {
            Values = new ClusterOptionsValues
            {
                MigrationType = migration.GetValueOrDefault("type"),
                MigrationNetwork = migration.GetValueOrDefault("network"),
                BwDefault = Limit(bwlimit, "default"),
                BwMigration = Limit(bwlimit, "migration"),
                BwMove = Limit(bwlimit, "move"),
                BwRestore = Limit(bwlimit, "restore"),
                BwClone = Limit(bwlimit, "clone"),
                HaShutdownPolicy = ha.GetValueOrDefault("shutdown_policy"),
                CrsHa = crs.GetValueOrDefault("ha"),
                CrsRebalanceOnStart = Flag(crs, "ha-rebalance-on-start"),
                CrsAutoRebalance = Flag(crs, "ha-auto-rebalance"),
                HttpProxy = maskSecrets ? ClusterOptionsRules.MaskProxy(TextOption(options, "http_proxy")) : TextOption(options, "http_proxy"),
                ReplicationNetwork = replication.GetValueOrDefault("network"),
                ReplicationType = replication.GetValueOrDefault("type"),
                CrsOther = ClusterOptionsRules.OtherCrs(crs),
                Fencing = TextOption(options, "fencing"),
                NextIdLower = Integer(nextId, "lower"),
                NextIdUpper = Integer(nextId, "upper"),
                TagShape = tagStyle.GetValueOrDefault("shape"),
                TagOrdering = tagStyle.GetValueOrDefault("ordering"),
                TagCaseSensitive = Flag(tagStyle, "case-sensitive"),
                TagColorMap = tagStyle.GetValueOrDefault("color-map"),
                RegisteredTags = Tags(options, "registered-tags"),
                UserTagAllow = userTags.GetValueOrDefault("user-allow"),
                UserTagAllowList = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("user-tag-access", out var access)
                                   && access.ValueKind == JsonValueKind.Object
                    ? Tags(access, "user-allow-list")
                    : ClusterOptionsRules.SplitTags(userTags.GetValueOrDefault("user-allow-list")),
                Console = TextOption(options, "console"),
                Keyboard = TextOption(options, "keyboard"),
                EmailFrom = TextOption(options, "email_from"),
                MacPrefix = TextOption(options, "mac_prefix"),
                MaxWorkers = NodeParsers.Number(options, "max_workers") is { } workers and >= 1 and <= int.MaxValue ? (int)workers : null,
                Description = TextOption(options, "description")
            }
        };
    }

    private static string? TextOption(JsonElement options, string name) =>
        options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out var value) && PveJson.Text(value) is { Length: > 0 } text ? text : null;

    /// <summary>Tag list: JSON array (Proxmox splits it) or "a;b" string.</summary>
    private static IReadOnlyList<string> Tags(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return [];
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(PveJson.Text).OfType<string>().Where(t => t.Length > 0).ToList()
            : ClusterOptionsRules.SplitTags(PveJson.Text(value));
    }

    private static bool? Flag(IReadOnlyDictionary<string, string> values, string key) =>
        values.GetValueOrDefault(key) switch { "1" or "true" => true, "0" or "false" => false, _ => null };

    private static int? Integer(IReadOnlyDictionary<string, string> values, string key) =>
        int.TryParse(values.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    ///     Composite property: "type=secure,network=10.0.0.0/24", "secure,network=…" (default key <paramref name="defaultKey" />) or
    ///     { type, network } object; empty if missing.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Properties(JsonElement element, string name, string defaultKey)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return result;
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (PveJson.Text(property.Value) is { Length: > 0 } text)
                    result[property.Name] = text;
            }

            return result;
        }

        foreach (var part in (PveJson.Text(value) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2)
                result[pair[0]] = pair[1];
            else
                result[defaultKey] = pair[0];
        }

        return result;
    }

    // ------------------------------------------------------------------ Audit: before and after

    /// <summary>Scheduled backup as read, as a request: its form describes the previous state (audit of a modification).</summary>
    public static BackupJobRequest Request(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new BackupJobRequest
        {
            Id = job.Id, Enabled = job.Enabled, Schedule = job.Schedule ?? "", Storage = job.Storage ?? "", Mode = job.Mode ?? "", Compress = job.Compress ?? "",
            Selection = job.Selection, VmIds = job.VmIds, Excluded = job.Excluded, Pool = job.Pool, Node = job.Node, KeepLast = job.KeepLast,
            KeepDaily = job.KeepDaily, KeepWeekly = job.KeepWeekly, KeepMonthly = job.KeepMonthly, NotesTemplate = job.NotesTemplate, Comment = job.Comment,
            FleecingStorage = job.FleecingStorage, NotificationMode = job.NotificationMode ?? "", BwLimitKib = job.BwLimitKib ?? 0,
            RepeatMissed = job.RepeatMissed, KeepHourly = job.KeepHourly ?? 0, Digest = BackupJobRules.Digest(job)
        };
    }

    /// <summary>
    ///     Request completed with the backup read: an advanced setting left null (caller that does not know it: scheduler, MCP,
    ///     "Add to") takes back its current value, instead of being removed.
    /// </summary>
    public static BackupJobRequest WithUntouched(BackupJobRequest request, BackupJobDto? previous)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request with
        {
            NotificationMode = request.NotificationMode ?? previous?.NotificationMode ?? "",
            BwLimitKib = request.BwLimitKib ?? previous?.BwLimitKib ?? 0,
            RepeatMissed = request.RepeatMissed ?? previous?.RepeatMissed ?? false,
            KeepHourly = request.KeepHourly ?? previous?.KeepHourly ?? 0
        };
    }

    /// <summary>HA group or rule as read, as a request.</summary>
    public static HaRuleRequest Request(HaPlacementDto placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return new HaRuleRequest
        {
            Name = placement.Name, Nodes = placement.Nodes, Strict = placement.Restricted, Failback = !placement.NoFailback, Resources = placement.Resources,
            Kind = placement.Kind == HaRuleKinds.Group ? HaRuleKinds.Node : placement.Kind, Affinity = placement.Affinity, Comment = placement.Comment,
            Enabled = !placement.Disabled
        };
    }

    /// <summary>
    ///     Values changed between two forms, "key: before → after" separated by ";" ("—": missing or empty), in the order of the
    ///     after form then the removed keys; "delete" (write instruction) is ignored. Empty if nothing changes.
    /// </summary>
    public static string Changes(IEnumerable<KeyValuePair<string, string?>> before, IEnumerable<KeyValuePair<string, string?>> after)
    {
        var old = Values(before);
        var next = Values(after);
        return string.Join(" ; ", next.Keys.Concat(old.Keys.Where(k => !next.ContainsKey(k)))
            .Where(k => old.GetValueOrDefault(k) != next.GetValueOrDefault(k))
            .Select(k => $"{k} : {old.GetValueOrDefault(k) ?? "—"} → {next.GetValueOrDefault(k) ?? "—"}"));

        static Dictionary<string, string> Values(IEnumerable<KeyValuePair<string, string?>> form)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in form)
            {
                if (key != "delete" && !string.IsNullOrWhiteSpace(value))
                    values[key] = value.Trim();
            }

            return values;
        }
    }

    // ------------------------------------------------------------------ Write

    /// <summary>POST /cluster/ha/groups (creation) or PUT /cluster/ha/groups/{group} (PVE 8).</summary>
    public static List<KeyValuePair<string, string?>> HaGroupForm(HaRuleRequest request, bool isCreate)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>();
        if (isCreate)
            form.Add(new("group", request.Name));
        form.Add(new("nodes", ClusterConfigRules.NodesText(request.Nodes)));
        form.Add(new("restricted", Bool(request.Strict)));
        form.Add(new("nofailback", Bool(!request.Failback)));
        return form;
    }

    /// <summary>
    ///     POST /cluster/ha/rules (creation) or PUT /cluster/ha/rules/{rule} (PVE 9): node affinity rule (nodes, strict) or between
    ///     resources (affinity positive or negative, never strict), comment (emptied: removed on modification), enabled or disabled.
    /// </summary>
    public static List<KeyValuePair<string, string?>> HaRuleForm(HaRuleRequest request, bool isCreate)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>();
        if (isCreate)
            form.Add(new("rule", request.Name));
        // "type" is required on modification too.
        var resource = request.Kind == HaRuleKinds.Resource;
        form.Add(new("type", resource ? HaRuleKinds.Resource : HaRuleKinds.Node));
        if (resource)
            form.Add(new("affinity", request.Affinity));
        else
        {
            form.Add(new("nodes", ClusterConfigRules.NodesText(request.Nodes)));
            form.Add(new("strict", Bool(request.Strict)));
        }

        form.Add(new("resources", string.Join(',', request.Resources)));
        if (request.Comment?.Trim() is { Length: > 0 } comment)
            form.Add(new("comment", comment));
        form.Add(new("disable", Bool(!request.Enabled)));
        if (!isCreate && string.IsNullOrWhiteSpace(request.Comment))
            form.Add(new("delete", "comment"));
        return form;
    }

    /// <summary>
    ///     POST /cluster/backup (creation, identifier included) or PUT /cluster/backup/{id}: emptied properties (selection left, node,
    ///     retention, note, comment) are removed by "delete" on modification.
    /// </summary>
    /// <param name="request">Backup to write.</param>
    /// <param name="isCreate">Creation (identifier written, nothing to remove).</param>
    /// <param name="otherRetention">
    ///     Retention read that the form does not show (<see cref="BackupJobDto.OtherRetention" />): kept, keep-all only without
    ///     any other number.
    /// </param>
    public static List<KeyValuePair<string, string?>> BackupJobForm(BackupJobRequest request, bool isCreate, string? otherRetention = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        if (isCreate)
            form.Add(new("id", request.Id));
        form.Add(new("schedule", request.Schedule.Trim()));
        form.Add(new("storage", request.Storage));
        form.Add(new("enabled", Bool(request.Enabled)));
        // Mode and compression written only if they are chosen; empty, those of the node (vzdump.conf) apply.
        Set("mode", request.Mode);
        Set("compress", request.Compress);

        Set("vmid", request.Selection == BackupSelection.VmIds ? Ids(request.VmIds) : null);
        Set("pool", request.Selection == BackupSelection.Pool ? request.Pool : null);
        Set("exclude", request.Selection == BackupSelection.All && request.Excluded.Count > 0 ? Ids(request.Excluded) : null);
        if (request.Selection == BackupSelection.All)
            form.Add(new("all", "1"));
        else if (!isCreate)
            delete.Add("all");
        Set("node", request.Node);
        Set("prune-backups", Prune(request, otherRetention));
        Set("notes-template", request.NotesTemplate);
        Set("comment", request.Comment);
        Set("fleecing", request.FleecingStorage is null ? null : request.FleecingStorage.Length == 0 ? "enabled=1" : $"enabled=1,storage={request.FleecingStorage}");
        // Advanced settings: null = unchanged (the request is completed by WithUntouched before writing), 0, empty or no = removed.
        if (request.BwLimitKib is not null)
            Set("bwlimit", request.BwLimitKib > 0 ? request.BwLimitKib.Value.ToString(CultureInfo.InvariantCulture) : null);
        if (request.RepeatMissed is not null)
            Set("repeat-missed", request.RepeatMissed.Value ? "1" : null);
        if (request.NotificationMode is not null)
            Set("notification-mode", request.NotificationMode);
        // Proxmox mail duplicating wilco's one: removed on request, never silently.
        if (request.DropProxmoxMail && !isCreate)
            delete.AddRange(["mailto", "mailnotification"]);
        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;

        void Set(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                form.Add(new(key, value.Trim()));
            else if (!isCreate)
                delete.Add(key);
        }
    }

    private static string? Prune(BackupJobRequest request, string? otherRetention)
    {
        var parts = new (string Key, int? Value)[]
        {
            ("keep-last", request.KeepLast), ("keep-hourly", request.KeepHourly), ("keep-daily", request.KeepDaily), ("keep-weekly", request.KeepWeekly),
            ("keep-monthly", request.KeepMonthly)
        }.Where(p => p.Value is > 0).Select(p => $"{p.Key}={p.Value!.Value.ToString(CultureInfo.InvariantCulture)}").ToList();
        // keep-all does not combine with any number (Proxmox refuses it): kept only if the form gives none.
        var counted = parts.Count > 0;
        parts.AddRange((otherRetention ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.StartsWith("keep-all=", StringComparison.Ordinal) || !counted));
        return parts.Count == 0 ? null : string.Join(',', parts);
    }

    private static readonly string[] _OtherRetentionKeys = ["keep-all", "keep-yearly"];

    /// <summary>Retention that the form does not show (keep-all, keep-yearly), "key=value,…"; null if there is none.</summary>
    private static string? OtherRetention(IReadOnlyDictionary<string, string> prune)
    {
        var other = _OtherRetentionKeys
            .Where(key => Keep(prune, key) is not null)
            .Select(key => $"{key}={Keep(prune, key)!.Value.ToString(CultureInfo.InvariantCulture)}")
            .ToList();
        return other.Count == 0 ? null : string.Join(',', other);
    }

    private static string Ids(IEnumerable<int> ids) => string.Join(',', ids.Distinct().Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));

    private static string Bool(bool value) => value ? "1" : "0";

    private static int? Keep(IReadOnlyDictionary<string, string> prune, string key) =>
        prune.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static long? Limit(IReadOnlyDictionary<string, string> limits, string key) =>
        limits.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? (long)value
            : null;
}
