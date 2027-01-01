using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Machine confirmed by the person (number, name), checked again just before each destructive action (deletion, overwriting restore,
///     retry included): Proxmox gives a freed number to the next machine, a queued or retried step must never hit it. Only markers drawn at
///     random at creation prove the identity: "meta: ctime", SMBIOS uuid and vmgenid of a VM, MAC of each card (VM and container). Volumes
///     (vm-105-disk-0) are derived from the number: never a marker. The configuration version only says "changed since", never "the same".
/// </summary>
public static class GuestIdentityRules
{
    /// <summary>Proxmox tasks that delete, recreate or restore a machine under its number (the task id is the number).</summary>
    private static readonly HashSet<string> _ReplacingTasks = new(StringComparer.Ordinal) { "qmcreate", "qmrestore", "qmdestroy", "vzcreate", "vzrestore", "vzdestroy" };

    /// <summary>A task of this type deletes, recreates or restores the machine of its number.</summary>
    public static bool IsReplacingTask(string? type) => type is not null && _ReplacingTasks.Contains(type);

    /// <summary>Volatile lines excluded from the configuration version: lock set and released by Proxmox, Proxmox digest (which covers it).</summary>
    private static readonly HashSet<string> _VolatileKeys = new(StringComparer.Ordinal) { "lock", "digest" };

    /// <summary>
    ///     Truth table (in order, the first line that applies decides):
    ///     0. deleted or created under this number since the confirmation (<paramref name="recreatedSince" />, Proxmox task finished without
    ///     error): Different, whatever the markers (a restore of the last archive keeps them all);
    ///     1. different name: Different; 2. different type (VM / container): Different;
    ///     3. a marker present on both sides differs: Different;
    ///     4. no marker at confirmation: Different if the machine has some now (a new one gets them), otherwise Unknown;
    ///     5. creation present on one side only: Different; 6. no common marker (all gone): Different;
    ///     7. recreated or restored under this number since the confirmation (new Proxmox task, or unreadable list) AND configuration changed:
    ///     Different (a restore may keep MAC and creation); 8. otherwise: Same.
    /// </summary>
    public static GuestIdentityVerdict Judge(GuestIdentity confirmed, GuestObservation now, bool replacedSince, bool recreatedSince = false)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentNullException.ThrowIfNull(now);
        if (recreatedSince)
            return GuestIdentityVerdict.Different;
        if (!string.Equals(confirmed.Name, now.Name, StringComparison.Ordinal))
            return GuestIdentityVerdict.Different;
        if (confirmed.Kind is { } kind && now.Kind is { } current && kind != current)
            return GuestIdentityVerdict.Different;
        var before = Markers(confirmed.CreatedAt, confirmed.Fingerprint);
        var after = Markers(now.CreatedAt, now.Fingerprint);
        var common = before.Keys.Intersect(after.Keys, StringComparer.Ordinal).ToList();
        if (common.Any(k => before[k] != after[k]))
            return GuestIdentityVerdict.Different;
        if (before.Count == 0)
            return after.Count > 0 ? GuestIdentityVerdict.Different : GuestIdentityVerdict.Unknown;
        if (before.ContainsKey(CtimeKey) != after.ContainsKey(CtimeKey) || common.Count == 0)
            return GuestIdentityVerdict.Different;
        if (replacedSince && ConfigChanged(confirmed.Digest, now.Digest))
            return GuestIdentityVerdict.Different;
        return GuestIdentityVerdict.Same;
    }

    /// <summary>
    ///     Does the action go? Same: yes. Unknown (no marker): only within the <paramref name="window" /> following the confirmation (name
    ///     typed again, "operations.identite.sans-repere" setting) and if nothing has deleted, recreated or restored this number since.
    ///     Different: no.
    /// </summary>
    /// <remarks>
    ///     Action that erases nothing (<paramref name="harmless" />: start, resume, maintenance stop): Unknown goes without a window, as long as
    ///     the task list is readable and nothing has deleted, recreated or restored this number (shutting down for maintenance a container
    ///     without a network card, with the same name and type as in the plan, neither cuts nor erases another machine).
    ///     Confirmation given by a click on the machine named just before (<paramref name="clickedUnread" />: task list unreadable at this click
    ///     or at the action): Unknown goes within the window counted from this click, for lack of a list (never when a task is seen).
    /// </remarks>
    public static bool Proceeds(GuestIdentityVerdict verdict, GuestIdentity confirmed, DateTimeOffset now, TimeSpan window, bool replacedSince,
        bool harmless = false, bool clickedUnread = false)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        var fresh = confirmed.CapturedAt is { } at && now >= at && now - at <= window;
        return verdict switch
        {
            GuestIdentityVerdict.Same => true,
            GuestIdentityVerdict.Unknown => !replacedSince && (harmless || fresh) || clickedUnread && fresh,
            _ => false
        };
    }

    /// <summary>
    ///     Nodes whose complete history of the number is read (<paramref name="nodes" />: name, online): a node already offline at confirmation
    ///     (<paramref name="offlineAtConfirm" />) and still offline has not run any task meanwhile, it is skipped; Blocker: the first offline
    ///     node that was not offline at confirmation (or list not read: null), hence no proof.
    /// </summary>
    public static (IReadOnlyList<string> Read, string? Blocker) HistoryNodes(IEnumerable<(string Name, bool Online)> nodes, IReadOnlyList<string>? offlineAtConfirm)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var read = new List<string>();
        foreach (var (name, online) in nodes)
        {
            if (online)
                read.Add(name);
            else if (offlineAtConfirm is null || !offlineAtConfirm.Contains(name, StringComparer.Ordinal))
                return (read, name);
        }

        return (read, null);
    }

    /// <summary>
    ///     Complete history of the tasks of this number since the confirmation (GET /nodes/{node}/tasks?vmid=&amp;since=&amp;source=all, one batch
    ///     per cluster node): /cluster/tasks only keeps the recent tasks (about 25 per node), a recreation soon drops out of it. true: a task
    ///     that deletes, recreates or restores this number (running or finished without error, excluding those already listed at confirmation
    ///     <paramref name="atConfirm" />); false: none, whole history read; null (no proof): no node, an unreadable or offline node (null batch),
    ///     or a full batch (<paramref name="pageLimit" /> lines: truncated).
    /// </summary>
    public static bool? ReplacedInHistory(IReadOnlyList<string>? atConfirm,
        IReadOnlyList<IReadOnlyList<(string? Type, string? Id, string? Upid, string? Status)>?> perNode, int pageLimit, int vmId)
    {
        ArgumentNullException.ThrowIfNull(perNode);
        if (perNode.Count == 0 || perNode.Any(page => page is null || page.Count >= pageLimit))
            return null;
        // "RUNNING": status of a running task in /nodes/{node}/tasks (pve-manager Tasks.pm); it counts as running.
        var rows = perNode.SelectMany(page => page!).Select(t => (t.Type, t.Id, t.Upid, Status: t.Status == "RUNNING" ? null : t.Status));
        return ReplacingTasks(rows, vmId).Except(atConfirm ?? [], StringComparer.Ordinal).Any();
    }

    /// <summary>A task that deletes, recreates or restores this number has appeared since the confirmation (or one of the two lists is unreadable).</summary>
    public static bool ReplacedSince(IReadOnlyList<string>? atConfirm, IReadOnlyList<string>? now) =>
        atConfirm is null || now is null || now.Except(atConfirm, StringComparer.Ordinal).Any();

    /// <summary>
    ///     The number has been deleted or created since the confirmation: a deletion or creation task of this number finished without error
    ///     (<see cref="RecreatingTasks" />) absent from the list taken at confirmation. One of the two lists unreadable: no (line 7 of
    ///     <see cref="Judge" /> already covers it, without blocking the retry of a failed deletion).
    /// </summary>
    public static bool RecreatedSince(IReadOnlyList<string>? atConfirm, IReadOnlyList<string>? recreatingNow) =>
        atConfirm is not null && recreatingNow is not null && recreatingNow.Except(atConfirm, StringComparer.Ordinal).Any();

    /// <summary>
    ///     Tasks (UPID) that deleted or created the number <paramref name="vmId" />: creation or deletion finished without error (status "OK" or
    ///     "WARNINGS"). A failed deletion leaves the machine: retrying the deletion remains possible.
    /// </summary>
    public static IReadOnlyList<string> RecreatingTasks(IEnumerable<(string? Type, string? Id, string? Upid, string? Status)> tasks, int vmId)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return [.. tasks.Where(t => t.Upid is { Length: > 0 } && t.Id == id && t.Type is "qmcreate" or "qmdestroy" or "vzcreate" or "vzdestroy"
                                     && Succeeded(t.Status))
            .Select(t => t.Upid!).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A deletion of this number that ended well is among the tasks, and was not there at the confirmation.</summary>
    public static bool Destroyed(IReadOnlyList<string>? atConfirm, IEnumerable<(string? Type, string? Id, string? Upid, string? Status)> tasks, int vmId)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return RecreatingTasks(tasks.Where(t => t.Type is "qmdestroy" or "vzdestroy"), vmId).Except(atConfirm ?? [], StringComparer.Ordinal).Any();
    }

    /// <summary>
    ///     Same identity without its vmgenid, which a rollback changes on the same machine; kept when it is the only marker (nothing else would
    ///     prove the machine).
    /// </summary>
    public static GuestIdentity WithoutGeneration(GuestIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var parts = identity.Fingerprint?.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("vmgenid=", StringComparison.Ordinal)).ToList() ?? [];
        return parts.Count == 0 && identity.CreatedAt is null ? identity : identity with { Fingerprint = parts.Count == 0 ? null : string.Join(';', parts) };
    }

    /// <summary>
    ///     Tasks (UPID) that delete, recreate or restore the number <paramref name="vmId" />, among (type, id, upid, status) of a Proxmox list:
    ///     running (no status) or finished without error ("OK", "WARNINGS"). A failed task ("already exists", lock) has replaced nothing.
    /// </summary>
    public static IReadOnlyList<string> ReplacingTasks(IEnumerable<(string? Type, string? Id, string? Upid, string? Status)> tasks, int vmId)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return [.. tasks.Where(t => t.Upid is { Length: > 0 } && t.Type is { } type && _ReplacingTasks.Contains(type) && t.Id == id && NotFailed(t.Status))
            .Select(t => t.Upid!).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Markers taken again after a wilco step of the same operation (rollback, snapshot, write, migration): the machine it changed remains
    ///     the same one. Yes only if the task list is readable, if each wilco task (<paramref name="own" />, null: write without a task) carries
    ///     this number and finished without error, and if no other task has deleted, recreated or restored this number since the baseline
    ///     (<paramref name="baseline" />, null: unreadable at confirmation, then none must appear). Otherwise the baseline stays: the judge
    ///     compares with the machine from before the step.
    /// </summary>
    public static bool Rebaselines(IReadOnlyList<string>? baseline, IReadOnlyList<(string? Type, string? Id, string? Upid, string? Status)>? tasks,
        IReadOnlyCollection<string?> own, int vmId)
    {
        ArgumentNullException.ThrowIfNull(own);
        if (tasks is null || own.Count == 0)
            return false;
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        foreach (var upid in own.OfType<string>())
        {
            if (upid.Split(':') is not { Length: > 6 } parts || parts[6] != id
                || tasks.FirstOrDefault(t => t.Upid == upid) is not { Upid: not null } mine || !Succeeded(mine.Status))
                return false;
        }

        var foreign = ReplacingTasks(tasks, vmId).Except(baseline ?? [], StringComparer.Ordinal).Except(own.OfType<string>(), StringComparer.Ordinal);
        return !foreign.Any();
    }

    private static bool Succeeded(string? status) => status is { } s && (s == "OK" || s.StartsWith("WARNINGS", StringComparison.Ordinal));

    private static bool NotFailed(string? status) => string.IsNullOrEmpty(status) || Succeeded(status);

    /// <summary>
    ///     Baseline taken again after a wilco step only if the step explains what changed: stable markers equal on both sides (creation, uuid,
    ///     network cards), only the vmgenid may differ (wilco rollback, which also restores the old name). A uuid, MAC or creation with another
    ///     value, a creation that appeared or disappeared, or no common marker left apart from vmgenid: baseline kept (a task list that moved
    ///     never counts as proof). No marker on either side: taken again (the verdict stays Unknown, never Same).
    /// </summary>
    public static bool RebaselineExplained(GuestIdentity before, GuestIdentity after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var was = Markers(before.CreatedAt, before.Fingerprint);
        var now = Markers(after.CreatedAt, after.Fingerprint);
        if (was.Count == 0 && now.Count == 0)
            return true;
        if (was.ContainsKey(CtimeKey) != now.ContainsKey(CtimeKey) || before.Kind is { } kind && after.Kind is { } current && kind != current)
            return false;
        var common = was.Keys.Intersect(now.Keys, StringComparer.Ordinal).Where(k => k != _GenerationKey).ToList();
        return common.Count > 0 && common.All(k => was[k] == now[k]);
    }

    /// <summary>
    ///     Baseline taken again after a return to a snapshot done by wilco (wilco task finished without error, checked separately): the VM
    ///     after the return carries either the markers from before (<see cref="RebaselineExplained" />), or those of the configuration of the
    ///     targeted snapshot (<paramref name="snapshot" />, read on the confirmed machine just before the return: a network card replaced since
    ///     goes back to the old MAC). The snapshot must have the same creation as the confirmed machine when both have one. Without a snapshot
    ///     read: the simple rule.
    /// </summary>
    public static bool RebaselineAfterRollback(GuestIdentity before, GuestIdentity? snapshot, GuestIdentity after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (RebaselineExplained(before, after))
            return true;
        if (snapshot is null || before.CreatedAt is { } born && snapshot.CreatedAt is { } then && born != then)
            return false;
        return Markers(snapshot.CreatedAt, snapshot.Fingerprint).Count > 0 && RebaselineExplained(snapshot, after);
    }

    private const string _GenerationKey = "vmgenid";

    /// <summary>Stable markers of a VM or a container: SMBIOS uuid, MAC of each card, vmgenid; null without any.</summary>
    public static string? Fingerprint(IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in config)
        {
            if (key == "smbios1" && Option(value, "uuid") is { Length: > 0 } uuid)
                parts.Add($"uuid={uuid.ToLowerInvariant()}");
            else if (key.StartsWith("net", StringComparison.Ordinal) && key.Length > 3 && key[3..].All(char.IsAsciiDigit) && Mac(value) is { } mac)
                parts.Add($"{key}={mac}");
            else if (key == "vmgenid" && value.Trim() is { Length: > 1 } generation && generation != "0")
                parts.Add($"vmgenid={generation.ToLowerInvariant()}");
        }

        return parts.Count == 0 ? null : string.Join(';', parts);
    }

    /// <summary>At least one stable marker (creation or fingerprint): otherwise the identity cannot be proven (short window after confirmation).</summary>
    public static bool HasStableMarker(DateTimeOffset? createdAt, string? fingerprint) => Markers(createdAt, fingerprint).Count > 0;

    /// <summary>Type read from the configuration: "lxc" (hostname, rootfs) or "qemu".</summary>
    public static string Kind(IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.ContainsKey("hostname") || config.ContainsKey("rootfs") ? "lxc" : "qemu";
    }

    /// <summary>
    ///     Configuration version: "lue|proxmox". "lue" covers the lines read apart from the volatile lines (lock, digest); "proxmox" is
    ///     Proxmox's digest (the whole file, snapshot sections included), empty when the machine is locked (the "lock:" line changes it on
    ///     unlocking alone).
    /// </summary>
    public static string Digest(IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var text = string.Join('\n', config.Where(c => !_VolatileKeys.Contains(c.Key)).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Value}"));
        var proxmox = config.ContainsKey("lock") ? "" : config.GetValueOrDefault("digest") ?? "";
        return $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16]}|{proxmox}";
    }

    /// <summary>Configuration changed between two versions (<see cref="Digest" />): different lines read, or different Proxmox digest outside a lock; unknown: changed.</summary>
    public static bool ConfigChanged(string? before, string? now)
    {
        if (before?.Split('|') is not [var read, var proxmox] || now?.Split('|') is not [var readNow, var proxmoxNow])
            return true;
        return read != readNow || proxmox.Length > 0 && proxmoxNow.Length > 0 && proxmox != proxmoxNow;
    }

    /// <summary>
    ///     What distinguishes the machine found from the confirmed machine (name, type, creation, uuid, network card, generation, recreated
    ///     since), for the refusal message; "aucun élément comparable" if the markers have disappeared.
    /// </summary>
    public static IReadOnlyList<string> Differences(GuestIdentity confirmed, GuestObservation now, bool replacedSince, bool recreatedSince = false)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentNullException.ThrowIfNull(now);
        var differences = new List<string>();
        if (recreatedSince)
            differences.Add(Resources.Messages.GuestIdentity_Diff_Recreated);
        if (!string.Equals(confirmed.Name, now.Name, StringComparison.Ordinal))
            differences.Add(Resources.Messages.GuestIdentity_Diff_Name);
        if (confirmed.Kind is { } kind && now.Kind is { } current && kind != current)
            differences.Add(Resources.Messages.GuestIdentity_Diff_Kind);
        var before = Markers(confirmed.CreatedAt, confirmed.Fingerprint);
        var after = Markers(now.CreatedAt, now.Fingerprint);
        if (before.ContainsKey(CtimeKey) != after.ContainsKey(CtimeKey) || before.GetValueOrDefault(CtimeKey) != after.GetValueOrDefault(CtimeKey))
            differences.Add(Resources.Messages.GuestIdentity_Diff_Created);
        foreach (var key in before.Keys.Intersect(after.Keys, StringComparer.Ordinal).Where(k => k != CtimeKey && before[k] != after[k]).Order(StringComparer.Ordinal))
            differences.Add(key switch
            {
                "uuid" => Resources.Messages.GuestIdentity_Diff_Uuid,
                "vmgenid" => Resources.Messages.GuestIdentity_Diff_Generation,
                _ => string.Format(CultureInfo.CurrentCulture, Resources.Messages.GuestIdentity_Diff_Mac, key)
            });
        if (differences.Count == 0 && replacedSince && ConfigChanged(confirmed.Digest, now.Digest))
            differences.Add(Resources.Messages.GuestIdentity_Diff_Config);
        if (differences.Count == 0)
            differences.Add(Resources.Messages.GuestIdentity_Diff_Unknown);
        return differences;
    }

    /// <summary>
    ///     Refusal message: different name, "expected / found"; no marker at confirmation, "impossible to prove"; otherwise what changed (one
    ///     item per line). Without a marker, <paramref name="window" /> window elapsed (waiting for a lock or a queue): says so, with its delay.
    /// </summary>
    public static string RefusalMessage(GuestIdentity confirmed, GuestObservation now, GuestIdentityVerdict verdict, bool replacedSince,
        TimeSpan? window = null, bool recreatedSince = false)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        ArgumentNullException.ThrowIfNull(now);
        var culture = CultureInfo.CurrentCulture;
        if (!string.Equals(confirmed.Name, now.Name, StringComparison.Ordinal))
            return string.Format(culture, Resources.Messages.GuestIdentity_Changed, confirmed.VmId, confirmed.Name, now.Name);
        if (verdict == GuestIdentityVerdict.Unknown)
            return !replacedSince && window is { } late
                ? string.Format(culture, Resources.Messages.GuestIdentity_NoMarkerLate, confirmed.VmId, confirmed.Name, (long)late.TotalSeconds)
                : string.Format(culture, Resources.Messages.GuestIdentity_NoMarker, confirmed.VmId, confirmed.Name);
        return string.Format(culture, Resources.Messages.GuestIdentity_ConfigChanged, confirmed.VmId, confirmed.Name,
            ObjectList.Block(Differences(confirmed, now, replacedSince, recreatedSince)));
    }

    private const string CtimeKey = "ctime";

    /// <summary>Markers of one side: creation (Unix seconds) and elements of the fingerprint.</summary>
    private static Dictionary<string, string> Markers(DateTimeOffset? createdAt, string? fingerprint)
    {
        var markers = fingerprint?.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0] != "digest")
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (createdAt is { } created)
            markers[CtimeKey] = created.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return markers;
    }

    private static string? Option(string value, string name) =>
        value.Split(',').Select(p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim() == name) is [_, var v] ? v.Trim() : null;

    /// <summary>MAC of a card: "hwaddr=…" (container) or "modèle=…" (VM, e.g. "virtio=BC:24:11:…").</summary>
    private static string? Mac(string value) =>
        value.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).Select(p => p[1].Trim())
            .FirstOrDefault(v => v.Length == 17 && v.Count(c => c == ':') == 5)?.ToUpperInvariant();
}
