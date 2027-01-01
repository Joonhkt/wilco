using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A line of the Proxmox dry run (GET …/prunebackups): backup, VM and mark (keep, remove, protected, renamed).</summary>
public sealed record StoragePruneEntry(string Node, string VolId, int VmId, string Mark);

/// <summary>
///     What the launched prune deletes: the shown backups still removed by the rule (<see cref="Delete" />), the shown ones that are missing
///     or now kept (<see cref="Gone" />, ignored) and the new ones the rule would remove (<see cref="Left" />, untouched).
/// </summary>
public sealed record StoragePurgeSelection(IReadOnlyList<StoragePurgeVolumeDto> Delete, int Gone, int Left);

/// <summary>
///     "Prune according to the rule" (pure core, tested): reading of the Proxmox dry run, counted preview (before, to delete, per VM), rule
///     in plain words and refusals (no rule, nothing to delete, a VM that would lose all its backups, name retyped wrong). Nothing is deleted here.
/// </summary>
public static class StoragePurgeRules
{
    /// <summary>Proxmox mark: backup that the rule removes.</summary>
    public const string Remove = "remove";

    /// <summary>Proxmox mark: protected backup, never removed.</summary>
    public const string Protected = "protected";

    private static readonly (string Key, Func<string> Text)[] _Keeps =
    [
        ("keep-last", () => Messages.StoragePurge_KeepLast), ("keep-hourly", () => Messages.StoragePurge_KeepHourly),
        ("keep-daily", () => Messages.StoragePurge_KeepDaily), ("keep-weekly", () => Messages.StoragePurge_KeepWeekly),
        ("keep-monthly", () => Messages.StoragePurge_KeepMonthly), ("keep-yearly", () => Messages.StoragePurge_KeepYearly)
    ];

    /// <summary>Lines of GET /nodes/{node}/storage/{id}/prunebackups; a line without volid is ignored.</summary>
    public static IReadOnlyList<StoragePruneEntry> Parse(string node, JsonElement list) =>
        list.ValueKind != JsonValueKind.Array
            ? []
            : [.. list.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("volid", out var v) && v.ValueKind == JsonValueKind.String)
                .Select(e => new StoragePruneEntry(node, e.GetProperty("volid").GetString()!, Int(e, "vmid"),
                    e.TryGetProperty("mark", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "keep"))];

    /// <summary>A rule that removes something: set and other than "keep-all".</summary>
    public static bool HasRule(string? rule) =>
        !string.IsNullOrWhiteSpace(rule) && !rule.Contains("keep-all=1", StringComparison.Ordinal)
        && Keeps(rule).Any(k => k.Value > 0);

    /// <summary>
    ///     Does the rule <paramref name="after" /> keep at least as many backups of each kind as <paramref name="before" />? A rule that removes nothing
    ///     keeps them all. Longer in one kind and shorter in another: no.
    /// </summary>
    public static bool KeepsAtLeast(string? before, string? after)
    {
        if (!HasRule(after))
            return true;
        if (!HasRule(before))
            return false;
        var kept = Keeps(after!);
        return Keeps(before!).All(k => kept.GetValueOrDefault(k.Key) >= k.Value);
    }

    /// <summary>The most backups of a VM, protected ones aside, that Proxmox accepts under this rule without pruning; null: no limit.</summary>
    public static int? Limit(string? rule) => HasRule(rule) ? Keeps(rule!).Values.Sum(kept => Math.Max(0, kept)) : null;

    /// <summary>The rule in plain words: "keep 3 last, 7 per day"; none: "keep everything".</summary>
    public static string RuleText(string? rule)
    {
        if (!HasRule(rule))
            return Messages.StoragePurge_KeepAll;
        var keeps = Keeps(rule!);
        var parts = _Keeps.Where(k => keeps.GetValueOrDefault(k.Key) > 0)
            .Select(k => k is { Key: "keep-last" } && keeps[k.Key] == 1 ? Messages.StoragePurge_KeepLastOne : F(k.Text(), keeps[k.Key].ToString(CultureInfo.CurrentCulture)));
        return F(Messages.StoragePurge_Keep, string.Join(", ", parts));
    }

    /// <summary>
    ///     Preview: backups before, to delete (sizes read from the storage content, by volid), protected ones kept, VMs that lose some
    ///     (those that lose the most first), and the reason for a refusal.
    /// </summary>
    public static StoragePurgePreviewDto Preview(string storage, string? rule, IReadOnlyList<string> nodes, IReadOnlyList<StoragePruneEntry> entries,
        IReadOnlyDictionary<string, long> sizes, IReadOnlyDictionary<int, string> names)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentNullException.ThrowIfNull(names);
        // A shared storage read from a single node; a local volid may exist on two nodes: counted by (node, volid).
        var unique = entries.DistinctBy(e => (e.Node, e.VolId)).ToList();
        long Size(StoragePruneEntry e) => sizes.GetValueOrDefault($"{e.Node}/{e.VolId}", sizes.GetValueOrDefault(e.VolId));
        var removed = unique.Where(e => e.Mark == Remove).ToList();
        var vms = unique.GroupBy(e => e.VmId)
            .Select(g => new StoragePurgeVmDto
            {
                VmId = g.Key, Name = names.GetValueOrDefault(g.Key), RemoveCount = g.Count(e => e.Mark == Remove), RemoveBytes = g.Where(e => e.Mark == Remove).Sum(Size),
                ProtectedCount = g.Count(e => e.Mark == Protected)
            })
            .Where(v => v.RemoveCount > 0)
            .OrderByDescending(v => v.RemoveCount).ThenBy(v => v.VmId)
            .ToList();
        // The latest backup of each VM stays: a rule that would remove them all (rule entered outside wilco) is refused.
        var emptied = unique.GroupBy(e => (e.Node, e.VmId)).FirstOrDefault(g => g.All(e => e.Mark == Remove));
        var refusal = !HasRule(rule) ? F(Messages.StoragePurge_NoRule, storage)
            : emptied is not null ? F(Messages.StoragePurge_LastKept, names.GetValueOrDefault(emptied.Key.VmId) ?? emptied.Key.VmId.ToString(CultureInfo.InvariantCulture))
            : removed.Count == 0 ? F(Messages.StoragePurge_Nothing, storage)
            : null;
        return new StoragePurgePreviewDto
        {
            Storage = storage, Rule = rule ?? "", RuleText = RuleText(rule), Nodes = nodes, BackupCount = unique.Count, BackupBytes = unique.Sum(Size),
            RemoveCount = removed.Count, RemoveBytes = removed.Sum(Size), ProtectedCount = unique.Count(e => e.Mark == Protected), Vms = vms, Refusal = refusal,
            RemoveVolumes = [.. removed.Select(e => new StoragePurgeVolumeDto(e.Node, e.VolId)).OrderBy(v => v.Node, StringComparer.Ordinal).ThenBy(v => v.VolId, StringComparer.Ordinal)]
        };
    }

    /// <summary>Prune refused (null: allowed): the reason of the preview, otherwise the retyped name that does not match.</summary>
    public static string? Refusal(StoragePurgePreviewDto preview, string? typed)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return preview.Refusal ?? (string.Equals(typed?.Trim(), preview.Storage, StringComparison.Ordinal) ? null : F(Messages.StoragePurge_Confirm, preview.Storage));
    }

    /// <summary>True if the rule read again at launch is no longer that of the shown preview (or if no preview was shown).</summary>
    public static bool Changed(StoragePurgePreviewDto preview, string? shownRule)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return shownRule is null || !string.Equals(shownRule, preview.Rule, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Backups to delete at launch: those shown AND still removed by the rule read again; never any other. A shown one that is missing
    ///     (or now kept) is ignored, a new one that the rule would remove is left: both are counted to be reported.
    /// </summary>
    public static StoragePurgeSelection Select(IReadOnlyCollection<StoragePurgeVolumeDto> shown, StoragePurgePreviewDto current)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(current);
        var now = current.RemoveVolumes.ToHashSet();
        var seen = shown.ToHashSet();
        var delete = shown.Distinct().Where(now.Contains).ToList();
        return new StoragePurgeSelection(delete, seen.Count - delete.Count, now.Count(v => !seen.Contains(v)));
    }

    /// <summary>
    ///     Identifier of a preview: the same for the same rule and the same backups to remove, another as soon as one changes (used for the preview
    ///     kept server side, shared by the window and the MCP tool).
    /// </summary>
    public static string PreviewId(string datacenterId, StoragePurgePreviewDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var i = CultureInfo.InvariantCulture;
        return McpPreviewRules.Id("purge_storage", datacenterId,
        [
            "rule=" + preview.Rule, "remove=" + preview.RemoveCount.ToString(i), "bytes=" + preview.RemoveBytes.ToString(i),
            "protected=" + preview.ProtectedCount.ToString(i), .. preview.Nodes.Select(n => "node=" + n),
            .. preview.Vms.Select(v => string.Create(i, $"vm={v.VmId}:{v.RemoveCount}:{v.ProtectedCount}")),
            .. preview.RemoveVolumes.Select(v => $"vol={v.Node}/{v.VolId}")
        ], preview.Storage, false);
    }

    /// <summary>What the launched prune says in addition to its deletions: shown ones missing and ignored, new ones untouched (empty: nothing).</summary>
    public static IReadOnlyList<string> Notes(StoragePurgeSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var notes = new List<string>();
        if (selection.Gone > 0)
            notes.Add(F(Words.Of(selection.Gone, Messages.StoragePurge_Gone_One, Messages.StoragePurge_Gone), selection.Gone.ToString(CultureInfo.CurrentCulture)));
        if (selection.Left > 0)
            notes.Add(F(Words.Of(selection.Left, Messages.StoragePurge_Left_One, Messages.StoragePurge_Left), selection.Left.ToString(CultureInfo.CurrentCulture)));
        return notes;
    }

    /// <summary>Audit detail of a launched prune: the rule, then deleted, ignored (missing) and new untouched ones.</summary>
    public static string AuditText(StoragePurgePreviewDto preview, StoragePurgeSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var c = CultureInfo.CurrentCulture;
        return AuditText(preview with { RemoveCount = selection.Delete.Count }) + Words.Semicolon
               + F(Messages.StoragePurge_AuditCounts, selection.Delete.Count.ToString(c), selection.Gone.ToString(c), selection.Left.ToString(c));
    }

    /// <summary>Audit detail of a prune: "nas: 1 backup to delete according to the rule (…)", number agreement (storage).</summary>
    public static string AuditText(StoragePurgePreviewDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return F(Words.Of(preview.RemoveCount, Messages.StoragePurge_Audit_One, Messages.StoragePurge_Audit), preview.Storage,
            preview.RemoveCount.ToString(CultureInfo.CurrentCulture), preview.RuleText);
    }

    private static Dictionary<string, int> Keeps(string rule) =>
        rule.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2 && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => int.Parse(g.First()[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);

    private static int Int(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v)
            ? v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0
            : 0;
}
