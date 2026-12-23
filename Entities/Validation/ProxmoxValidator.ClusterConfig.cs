using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Cluster configuration: HA groups and rules, scheduled backups, datacenter options (shared by front end + API).</summary>
public static partial class ProxmoxValidator
{
    /// <summary>Highest priority of a node in an HA group or rule (Proxmox: 0 to 1000).</summary>
    public const int MaxHaPriority = 1000;

    /// <summary>Longest retention (number of backups kept per category).</summary>
    public const int MaxKeep = 9999;

    /// <summary>Highest accepted throughput: 10,240 MB/s, in KiB/s.</summary>
    public const long MaxBwlimitKib = 10_240L * 1024;

    private static readonly string[] _CalendarWords =
        ["minutely", "hourly", "daily", "weekly", "monthly", "yearly", "annually", "quarterly", "semiannually"];

    /// <summary>Identifier of an HA group or rule, of a scheduled backup.</summary>
    public static string? ConfigId(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.ConfigId().IsMatch(value) ? Messages.Validation_ConfigId : null;

    /// <summary>
    ///     Proxmox calendar ("calendar event"): one word (daily, weekly, hourly…), or "[days] [date] [time]": days "mon..fri",
    ///     date "*-*-01", time "21:00", "8..17:0/15", "*/30" (minutes).
    /// </summary>
    public static string? BackupSchedule(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            return Messages.Validation_Schedule;
        var text = value.Trim().ToLowerInvariant();
        if (_CalendarWords.Contains(text, StringComparer.Ordinal))
            return null;
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 3)
            return Messages.Validation_Schedule;
        var index = 0;
        if (RegexPatterns.CalendarWeekdays().IsMatch(tokens[0]))
            index++;
        if (index < tokens.Length && tokens[index].Contains('-', StringComparison.Ordinal))
        {
            if (!CalendarDate(tokens[index]))
                return Messages.Validation_Schedule;
            index++;
        }

        if (index < tokens.Length)
        {
            if (!CalendarTime(tokens[index]))
                return Messages.Validation_Schedule;
            index++;
        }

        return index == tokens.Length ? null : Messages.Validation_Schedule;
    }

    /// <summary>HA priority typed for a node: a number from 0 to <see cref="MaxHaPriority" />, otherwise the message (empty or letters included).</summary>
    public static string? HaPriorityText(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) && priority is >= 0 and <= MaxHaPriority
            ? null
            : Messages.Validation_HaRulePriority;

    /// <summary>HA group (PVE 8) or rule (PVE 9); <paramref name="knownNodes" />: nodes of the cluster (null: not checked).</summary>
    public static string? HaRule(HaRuleRequest request, bool usesRules, IReadOnlyCollection<string>? knownNodes = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ConfigId(request.Name) is { } name)
            return name;
        if (usesRules && RuleComment(request.Comment) is { } comment)
            return comment;
        if (request.Kind == HaRuleKinds.Resource)
            return !usesRules || request.Affinity is not (HaRuleKinds.Together or HaRuleKinds.Apart) ? Messages.Validation_HaAffinity
                : request.Resources.Count < 2 || request.Resources.Any(r => !RegexPatterns.HaSid().IsMatch(r ?? ""))
                                              || request.Resources.Distinct(StringComparer.Ordinal).Count() != request.Resources.Count
                    ? Messages.Validation_HaAffinityResources
                    : null;
        if (request.Kind != HaRuleKinds.Node)
            return Messages.Validation_HaAffinity;
        if (request.Nodes.Count == 0 || request.Nodes.Select(n => n.Node).Distinct(StringComparer.Ordinal).Count() != request.Nodes.Count)
            return Messages.Validation_HaRuleNodes;
        foreach (var node in request.Nodes)
        {
            if (NodeName(node.Node) is { } invalid)
                return invalid;
            if (node.Priority is < 0 or > MaxHaPriority)
                return Messages.Validation_HaRulePriority;
            if (knownNodes is not null && !knownNodes.Contains(node.Node, StringComparer.Ordinal))
                return string.Format(CultureInfo.CurrentCulture, Messages.Validation_HaRuleUnknownNode, node.Node);
        }

        if (!usesRules)
            return null;
        return request.Resources.Count == 0 || request.Resources.Any(r => !RegexPatterns.HaSid().IsMatch(r ?? ""))
                                             || request.Resources.Distinct(StringComparer.Ordinal).Count() != request.Resources.Count
            ? Messages.Validation_HaRuleResources
            : null;
    }

    /// <summary>
    ///     The message of <see cref="HaRule" /> only says that a choice is not made yet (no node, no VM): a window only shows it
    ///     once the field has been touched; <paramref name="vms" /> distinguishes VMs from nodes.
    /// </summary>
    public static bool IsHaChoicePending(string? error, bool vms) =>
        error is not null && (error == (vms ? Messages.Validation_HaRuleResources : Messages.Validation_HaRuleNodes)
                              || (vms && error == Messages.Validation_HaAffinityResources));

    /// <summary>Scheduled backup; the identifier is only checked at creation.</summary>
    public static string? BackupJob(BackupJobRequest request, bool isCreate)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (isCreate && ConfigId(request.Id) is { } id)
            return id;
        // Lists set to null in the JSON ("vmid", "exclude"): refused cleanly (400), never a 500 error.
        if (request.VmIds is null || request.Excluded is null)
            return Messages.Validation_BackupSelection;
        if ((BackupSchedule(request.Schedule) ?? StorageId(request.Storage)) is { } invalid)
            return invalid;
        // Empty: not written, the node's value (vzdump.conf) applies.
        if (request.Mode is not ("" or "snapshot" or "suspend" or "stop"))
            return Messages.Validation_BackupMode;
        if (request.Compress is not ("" or "0" or "gzip" or "lzo" or "zstd"))
            return Messages.Validation_BackupCompress;
        if (request.FleecingStorage is { Length: > 0 } fleecing && StorageId(fleecing) is { } badFleecing)
            return badFleecing;
        if (request.NewFleecingFolder is { } folder)
        {
            if (FleecingFolder(folder) is { } badFolder)
                return badFolder;
            if (!string.Equals(request.FleecingStorage, folder.Storage.Trim(), StringComparison.Ordinal))
                return Messages.Validation_FleecingFolderStorage;
        }

        var selection = request.Selection switch
        {
            BackupSelection.All => true,
            BackupSelection.VmIds => request.VmIds.Count > 0 && request.VmIds.All(ValidVmId),
            BackupSelection.Pool => !string.IsNullOrWhiteSpace(request.Pool) && RegexPatterns.PoolId().IsMatch(request.Pool),
            _ => false
        };
        if (!selection || !request.Excluded.All(ValidVmId))
            return Messages.Validation_BackupSelection;
        if (!string.IsNullOrEmpty(request.Node) && NodeName(request.Node) is { } node)
            return node;
        if (new[] { request.KeepLast, request.KeepDaily, request.KeepWeekly, request.KeepMonthly }.Any(k => k is < 1 or > MaxKeep))
            return Messages.Validation_BackupKeep;
        // Hourly retention, throughput, catch-up, notification: null = unchanged, 0 or empty = removed.
        if (request.KeepHourly is < 0 or > MaxKeep)
            return Messages.Validation_BackupKeep;
        if (request.BwLimitKib is { } bw && bw != 0 && Bwlimit(bw) is { } badBw)
            return badBw;
        if (request.NotificationMode is not (null or "" or "auto" or "notification-system" or "legacy-sendmail"))
            return Messages.Validation_BackupNotificationMode;
        return OneLine(request.NotesTemplate) && OneLine(request.Comment) ? null : Messages.Validation_BackupText;
    }

    /// <summary>
    ///     Fleecing folder to create: storage name, absolute path readable by the script ("dirs"), never the root or a system
    ///     folder (/etc, /proc, /usr…), at least one node, each valid and listed only once.
    /// </summary>
    public static string? FleecingFolder(FleecingFolderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (StorageId(request.Storage?.Trim()) is { } storage)
            return storage;
        if (NodeSshRules.DirsArgument(request.Path) is not { } path)
            return Messages.Validation_FleecingPath;
        if (FleecingRules.IsSystemPath(path))
            return Messages.Validation_FleecingPathSystem;
        // "nodes": null in the JSON: refused like an empty list (400), never a 500 error.
        return request.Nodes is not { Count: > 0 } nodes || nodes.Any(n => NodeName(n) is not null)
                                                         || nodes.Distinct(StringComparer.Ordinal).Count() != nodes.Count
            ? Messages.Validation_FleecingNodes
            : null;
    }

    /// <summary>
    ///     Cluster options, group by group (only the fields of the written group count: an unknown value of another group, read from
    ///     Proxmox, does not block); null if everything is valid, otherwise the message of the first refused field.
    /// </summary>
    public static string? ClusterOptions(ClusterOptionsValues values, ClusterOptionsGroup group)
    {
        ArgumentNullException.ThrowIfNull(values);
        return group switch
        {
            ClusterOptionsGroup.Migration => values.MigrationType is not (null or "secure" or "insecure")
                ? Messages.Validation_MigrationType
                : MigrationNetwork(values.MigrationNetwork) ?? MigrationNetwork(values.ReplicationNetwork),
            ClusterOptionsGroup.Bandwidth => new[] { values.BwDefault, values.BwMigration, values.BwMove, values.BwRestore, values.BwClone }.Select(Bwlimit).FirstOrDefault(m => m is not null),
            ClusterOptionsGroup.Ha => Choice(values.HaShutdownPolicy, ClusterOptionsRules.ShutdownPolicies) ?? Choice(values.Fencing, ClusterOptionsRules.Fencings)
                ?? (values.CrsHa is null || RegexPatterns.OptionWord().IsMatch(values.CrsHa) ? null : Messages.Validation_ClusterOptionChoice),
            ClusterOptionsGroup.NextId => NextIdLower(values.NextIdLower) ?? NextIdUpper(values.NextIdUpper, values.NextIdLower),
            ClusterOptionsGroup.Tags => Choice(values.TagShape, ClusterOptionsRules.TagShapes) ?? Choice(values.TagOrdering, ClusterOptionsRules.TagOrderings)
                ?? Choice(values.UserTagAllow, ClusterOptionsRules.UserTagAllows) ?? RegisteredTags(values.RegisteredTags)
                ?? values.UserTagAllowList.Select(GuestTag).FirstOrDefault(m => m is not null)
                ?? (values.TagColorMap is null || RegexPatterns.TagColorMap().IsMatch(values.TagColorMap) ? null : Messages.Validation_ClusterOptionChoice),
            ClusterOptionsGroup.Console => Choice(values.Console, ClusterOptionsRules.Consoles) ?? Choice(values.Keyboard, ClusterOptionsRules.Keyboards),
            ClusterOptionsGroup.Misc => EmailFrom(values.EmailFrom) ?? MacPrefix(values.MacPrefix) ?? MaxWorkers(values.MaxWorkers) ?? ClusterNotes(values.Description)
                                        ?? HttpProxy(values.HttpProxy),
            _ => Messages.Validation_ClusterOptionChoice
        };
    }

    /// <summary>Proxmox HTTP proxy: "http://hôte:port" (http only, like the datacenter.cfg schema), without spaces or commas; empty: none.</summary>
    public static string? HttpProxy(string? value) =>
        string.IsNullOrWhiteSpace(value) || RegexPatterns.HttpProxy().IsMatch(value.Trim()) ? null : Messages.Validation_HttpProxy;

    /// <summary>Migration network: a CIDR network (empty: the cluster one).</summary>
    public static string? MigrationNetwork(string? value) =>
        string.IsNullOrEmpty(value) || (value.Contains('/', StringComparison.Ordinal) && NetworkAddress.NetworkOf(value) is not null) ? null : Messages.Validation_MigrationNetwork;

    /// <summary>Throughput in KiB/s: from 1 KiB/s to 10,240 MB/s (empty: no limit).</summary>
    public static string? Bwlimit(long? kib) => kib is null or >= 1 and <= MaxBwlimitKib ? null : Messages.Validation_Bwlimit;

    /// <summary>First proposed number: from 100 to 999,999,999 (empty: 100).</summary>
    public static string? NextIdLower(int? value) =>
        value is null or >= ClusterOptionsRules.DefaultNextIdLower and <= ClusterOptionsRules.MaxNextIdLower ? null : Messages.Validation_NextIdLower;

    /// <summary>Last number (excluded): up to 1,000,000,000 and above the first one (empty: 1,000,000).</summary>
    public static string? NextIdUpper(int? value, int? lower) =>
        value is null || (value <= ClusterOptionsRules.MaxNextIdUpper && value > (lower ?? ClusterOptionsRules.DefaultNextIdLower)) ? null : Messages.Validation_NextIdUpper;

    /// <summary>Sender of Proxmox mails: an address (empty: root@host name).</summary>
    public static string? EmailFrom(string? value) =>
        string.IsNullOrWhiteSpace(value) || IntegrationValidator.Email(value.Trim()) is null ? null : Messages.Validation_EmailFrom;

    /// <summary>MAC prefix: 1 to 3 bytes, the first one even (unicast address, Proxmox rule); empty: BC:24:11.</summary>
    public static string? MacPrefix(string? value) =>
        string.IsNullOrWhiteSpace(value) || RegexPatterns.MacPrefix().IsMatch(value.Trim()) ? null : Messages.Validation_MacPrefix;

    /// <summary>Parallel tasks per node: at least 1 (empty: 4).</summary>
    public static string? MaxWorkers(int? value) => value is null or >= 1 and <= MaxClusterWorkers ? null : Messages.Validation_MaxWorkers;

    /// <summary>Cluster notes: 64 KiB at most (Proxmox schema).</summary>
    public static string? ClusterNotes(string? value) => value is null || value.Length <= MaxClusterNotesLength ? null : Messages.Validation_ClusterNotes;

    /// <summary>Declared tags: each one valid (VM tag rule), without duplicates.</summary>
    public static string? RegisteredTags(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return tags.Select(GuestTag).FirstOrDefault(m => m is not null)
               ?? (tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Count ? Messages.Validation_GuestTags_Duplicate : null);
    }

    /// <summary>Ceiling of parallel tasks (input safeguard; Proxmox sets none).</summary>
    public const int MaxClusterWorkers = 1024;

    /// <summary>Length of the cluster notes (description, 64 KiB in the Proxmox schema).</summary>
    public const int MaxClusterNotesLength = 64 * 1024;

    private static string? Choice(string? value, string[] allowed) => value is null || allowed.Contains(value, StringComparer.Ordinal) ? null : Messages.Validation_ClusterOptionChoice;

    private static bool ValidVmId(int id) => id is >= 100 and <= 999_999_999;

    private static bool OneLine(string? text) => text is null || (text.Length <= MaxDescriptionLength && !text.Contains('\n', StringComparison.Ordinal));

    /// <summary>"2026-*-01", "*-01" (month-day), each part readable, month from 1 to 12 and day from 1 to 31.</summary>
    private static bool CalendarDate(string token)
    {
        var parts = token.Split('-');
        if (parts.Length is < 2 or > 3)
            return false;
        var (month, day) = (parts[^2], parts[^1]);
        return parts.All(p => RegexPatterns.CalendarPart().IsMatch(p)) && InRange(month, 1, 12) && InRange(day, 1, 31);
    }

    /// <summary>"21:00", "8..17:0/15", "02:30:00", "*/30" (minutes only).</summary>
    private static bool CalendarTime(string token)
    {
        var parts = token.Split(':');
        if (parts.Length > 3 || !parts.All(p => RegexPatterns.CalendarPart().IsMatch(p)))
            return false;
        return parts.Length switch
        {
            1 => InRange(parts[0], 0, 59),
            2 => InRange(parts[0], 0, 23) && InRange(parts[1], 0, 59),
            _ => InRange(parts[0], 0, 23) && InRange(parts[1], 0, 59) && InRange(parts[2], 0, 59)
        };
    }

    /// <summary>Each value of a part (excluding the repetition step) in [min, max]; "*" always passes.</summary>
    private static bool InRange(string part, int min, int max) =>
        part.Split(',').Select(item => item.Split('/')[0]).Where(v => v != "*")
            .SelectMany(v => v.Split("..", StringSplitOptions.None))
            .All(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max);
}
