using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What changes in a pool on save: VMs and storages added or removed, comment.</summary>
public sealed record PoolChanges(
    IReadOnlyList<int> Added,
    IReadOnlyList<int> Removed,
    IReadOnlyList<string> StoragesAdded,
    IReadOnlyList<string> StoragesRemoved,
    bool CommentChanged)
{
    public bool None => Added.Count == 0 && Removed.Count == 0 && StoragesAdded.Count == 0 && StoragesRemoved.Count == 0 && !CommentChanged;
}

/// <summary>Resource pools (Pools tab of the datacenter), pure core shared by front + API.</summary>
public static class PoolRules
{
    /// <summary>
    ///     Difference between the pool read (null: creation) and the wanted pool. When the request says what the person saw, only what they
    ///     changed applies: a VM or a storage that came in or left since the window was opened stays as it is.
    /// </summary>
    public static PoolChanges Changes(ResourcePoolDto? current, PoolRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var before = current?.Vms.Select(v => v.VmId).ToHashSet() ?? [];
        var after = request.VmIds.ToHashSet();
        var storagesBefore = current?.Storages.ToHashSet(StringComparer.Ordinal) ?? [];
        var storagesAfter = request.Storages.ToHashSet(StringComparer.Ordinal);
        var seen = request.SeenVmIds?.ToHashSet();
        var storagesSeen = request.SeenStorages?.ToHashSet(StringComparer.Ordinal);
        return new PoolChanges(
            [.. after.Except(before).Where(v => seen?.Contains(v) != true).Order()], [.. before.Except(after).Where(v => seen?.Contains(v) != false).Order()],
            [.. storagesAfter.Except(storagesBefore).Where(s => storagesSeen?.Contains(s) != true).Order(StringComparer.Ordinal)],
            [.. storagesBefore.Except(storagesAfter).Where(s => storagesSeen?.Contains(s) != false).Order(StringComparer.Ordinal)],
            (current?.Comment ?? "").Trim() != (request.Comment ?? "").Trim());
    }

    /// <summary>Chosen VMs that are in another pool: they leave it (a VM is only in one pool in Proxmox).</summary>
    /// <param name="poolOf">Current pool of each VM (null: none).</param>
    /// <param name="pool">Saved pool.</param>
    /// <param name="vmIds">Chosen VMs.</param>
    public static IReadOnlyList<(int VmId, string From)> Moves(IReadOnlyDictionary<int, string?> poolOf, string pool, IEnumerable<int> vmIds)
    {
        ArgumentNullException.ThrowIfNull(poolOf);
        return
        [
            .. vmIds.Distinct().Order()
                .Select(v => (VmId: v, From: poolOf.GetValueOrDefault(v)))
                .Where(m => !string.IsNullOrEmpty(m.From) && m.From != pool)
                .Select(m => (m.VmId, m.From!))
        ];
    }

    /// <summary>Proxmox refuses to delete a pool that still has members (VM or storage).</summary>
    public static bool IsEmpty(ResourcePoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return pool.Vms.Count == 0 && pool.Storages.Count == 0;
    }
}

/// <summary>
///     HA rules "keep together" and "keep apart" (PVE 9, resource-affinity), pure core shared by front + API: refusals stated before
///     saving. Proxmox offers no "strict" for them: the rule is always applied.
/// </summary>
public static class HaResourceAffinityRules
{
    /// <summary>
    ///     What prevents the requested rule: more VMs to keep apart than online nodes, or another active rule of the opposite meaning that already
    ///     binds two of its VMs. Null: nothing. A disabled rule (Enabled false) contradicts nothing.
    /// </summary>
    /// <param name="request">Requested rule.</param>
    /// <param name="placements">Rules read.</param>
    /// <param name="onlineNodes">Online nodes.</param>
    /// <param name="label">Readable name of a resource ("vm:101" → "app-demo1").</param>
    public static string? Problem(HaRuleRequest request, IReadOnlyList<HaPlacementDto> placements, int onlineNodes, Func<string, string> label)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(label);
        if (request.Kind != HaRuleKinds.Resource || !request.Enabled)
            return null;
        if (request.Affinity == HaRuleKinds.Apart && request.Resources.Count > onlineNodes)
            return string.Format(CultureInfo.CurrentCulture, Messages.HaAffinity_TooManyApart, request.Resources.Count, onlineNodes);
        foreach (var other in placements.Where(p => p.Kind == HaRuleKinds.Resource && !p.Disabled && p.Name != request.Name && p.Affinity != request.Affinity)
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var shared = other.Resources.Intersect(request.Resources, StringComparer.Ordinal).ToList();
            if (shared.Count >= 2)
                return string.Format(CultureInfo.CurrentCulture,
                    other.Affinity == HaRuleKinds.Together ? Messages.HaAffinity_ContradictsTogether : Messages.HaAffinity_ContradictsApart,
                    other.Name, ObjectList.Block(shared.Select(label)));
        }

        return null;
    }

    /// <summary>
    ///     Refusal of a type change on edit (PVE 9): "preferred nodes" ↔ "between VMs", or "keep together" ↔ "keep apart".
    ///     Proxmox does not accept the first and the screen locks both: the API refuses too. Null: same type, or PVE 8 group.
    /// </summary>
    /// <param name="previous">Rule read before the edit.</param>
    /// <param name="request">Requested rule.</param>
    public static string? TypeChange(HaPlacementDto previous, HaRuleRequest request)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(request);
        if (previous.Kind == HaRuleKinds.Group)
            return null;
        var changed = request.Kind != previous.Kind || previous.Kind == HaRuleKinds.Resource && request.Affinity != previous.Affinity;
        return changed ? string.Format(CultureInfo.CurrentCulture, Messages.HaAffinity_TypeLocked, previous.Name) : null;
    }
}

/// <summary>pvesr replications (Replication tab of the datacenter), pure core shared by front + API.</summary>
public static class ReplicationJobRules
{
    /// <summary>Calendars offered by the window (a free calendar remains possible).</summary>
    public static readonly IReadOnlyList<string> Schedules = ["*/5", "*/15", "*/30", "*:00", "02:00"];

    /// <summary>State of a job: disabled, then failed, then never run, then late (more than <paramref name="lateHours" /> h), otherwise up to date.</summary>
    public static ReplicationStatus Status(bool disabled, DateTimeOffset? lastSync, int failCount, string? error, DateTimeOffset now, int lateHours)
    {
        if (disabled)
            return ReplicationStatus.Disabled;
        if (failCount > 0 || !string.IsNullOrWhiteSpace(error))
            return ReplicationStatus.Failed;
        if (lastSync is not { } last)
            return ReplicationStatus.Pending;
        return now - last > TimeSpan.FromHours(Math.Max(1, lateHours)) ? ReplicationStatus.Late : ReplicationStatus.Ok;
    }

    /// <summary>PUT /cluster/replication/{id}: calendar, rate and comment; a cleared rate or comment is removed ("delete").</summary>
    public static List<KeyValuePair<string, string?>> Form(ReplicationJobRequest request, ReplicationJobDto previous)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(previous);
        var form = new List<KeyValuePair<string, string?>> { new("schedule", request.Schedule.Trim()) };
        var delete = new List<string>();
        if (request.Rate is { } rate)
            form.Add(new("rate", rate.ToString(CultureInfo.InvariantCulture)));
        else if (previous.Rate is not null)
            delete.Add("rate");
        if (request.Comment is { Length: > 0 } comment && comment.Trim().Length > 0)
            form.Add(new("comment", comment.Trim()));
        else if (!string.IsNullOrEmpty(previous.Comment))
            delete.Add("comment");
        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;
    }

    /// <summary>VM of a job "101-0"; null if the identifier does not have this form.</summary>
    public static int? VmId(string? id) =>
        id?.Split('-') is [var vm, var num] && int.TryParse(vm, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                                            && int.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? vmId
            : null;
}
