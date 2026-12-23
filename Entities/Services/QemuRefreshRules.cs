using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Node seen by "Relaunch by migration": used and total RAM (0: unknown, never a target).</summary>
public sealed record QemuRefreshNode(string Name, bool Online, long MemUsed, long MemTotal);

/// <summary>VM to relaunch: its node, the RAM it takes on the host, the nodes where Proxmox (and the maintenance) let it go.</summary>
public sealed record QemuRefreshGuest(int VmId, string Node, long Mem, IReadOnlySet<string> Allowed);

/// <summary>Why a VM has no target.</summary>
public enum QemuRefreshBlock
{
    None,

    /// <summary>No node with the most recent QEMU can receive it (constraints, maintenance).</summary>
    NoTarget,

    /// <summary>The possible nodes would exceed the RAM reserve.</summary>
    NoRoom
}

/// <summary>Planned migration, in launch order (one VM from each node in turn); <c>To</c> null: no target.</summary>
public sealed record QemuRefreshMove(int VmId, string From, string? To, QemuRefreshBlock Block);

/// <summary>Small Ceph disks of a non-migratable VM: to move then put back (empty if too large); tpmstate apart (restart).</summary>
public sealed record QemuCephDisks(IReadOnlyList<GuestDisk> Disks, long TotalBytes, IReadOnlyList<GuestDisk> NeedsRestart);

/// <summary>
///     "Relaunch by live migration" (pure core, tested): VMs on a QEMU older than the one installed on
///     their node, targets that have the most recent QEMU, placement in turn by source node under the RAM reserve, small Ceph
///     disks of a non-migratable VM. An unreadable version is never guessed: the VM is not listed, the node is never a target.
/// </summary>
public static partial class QemuRefreshRules
{
    /// <summary>Upstream number ("9.0.2" of "9.0.2-4"); null if unreadable.</summary>
    public static Version? Upstream(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || UpstreamRegex().Match(text.Trim()) is not { Success: true } match)
            return null;
        var parts = match.Value.Split('.').Select(p => int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var n) ? n : -1).ToArray();
        return parts.Any(p => p < 0) ? null : new Version(parts[0], parts[1], parts.Length > 2 ? parts[2] : 0);
    }

    /// <summary>The VM runs on a QEMU older than the one installed on its node (both readable).</summary>
    public static bool Outdated(string? runningQemu, string? installedOnItsNode) =>
        Upstream(runningQemu) is { } running && Upstream(installedOnItsNode) is { } installed && installed > running;

    /// <summary>
    ///     QEMU process surely started after <paramref name="reference" /> (known uptime): VM already relaunched. Proxmox truncates the uptime to the
    ///     second: the start is at the earliest one second before "now − uptime"; a VM relaunched just before the reference is therefore
    ///     never counted as done (relaunched once too many rather than left on the old QEMU).
    /// </summary>
    public static bool DoneSince(long? uptimeSeconds, DateTimeOffset now, DateTimeOffset reference) =>
        uptimeSeconds is >= 0 && now - TimeSpan.FromSeconds(uptimeSeconds.Value + 1) >= reference;

    /// <summary>Possible destination nodes: online (those of the dictionary), other than the source, with the most recent QEMU of the cluster.</summary>
    public static IReadOnlyList<string> Targets(string source, IReadOnlyDictionary<string, string?> installedByNode)
    {
        var versions = installedByNode.Select(n => (n.Key, Version: Upstream(n.Value))).Where(n => n.Version is not null).ToList();
        if (versions.Count == 0)
            return [];
        var highest = versions.Max(n => n.Version)!;
        return versions.Where(n => n.Version == highest && !string.Equals(n.Key, source, StringComparison.Ordinal)).Select(n => n.Key)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     What prevents a live migration without copy ("blk"): local resources (PCI/USB…), storages of local
    ///     disks, local ISOs; empty: migratable. A local disk is never copied by this tool: the VM must be restarted.
    /// </summary>
    public static IReadOnlyList<string> LocalBlockers(IReadOnlyList<string> resources, IReadOnlyList<string>? localStorages, IReadOnlyList<string>? localCds) =>
        [.. resources, .. localStorages ?? [], .. localCds ?? []];

    /// <summary>The VM fits on the node without exceeding 100 − reserve % of its RAM (unknown RAM: never).</summary>
    public static bool Fits(long memUsed, long memTotal, long need, int reservePercent) =>
        memTotal > 0 && memUsed + need <= (long)(memTotal * (1 - reservePercent / 100.0));

    /// <summary>
    ///     Order and targets: one VM from each source node in turn (nodes and VMs in order), each to the permitted target
    ///     (<paramref name="targets" /> ∩ <see cref="QemuRefreshGuest.Allowed" />) least loaded after its arrival, under the reserve; the RAM
    ///     of the VM moves from source to destination before placing the next one. A VM without room goes back to the end of its node's queue (script:
    ///     rounds): a VM that left later may free its target for it; it stays without room when all the waiting VMs have been
    ///     tried since the last placement.
    /// </summary>
    public static IReadOnlyList<QemuRefreshMove> Plan(IReadOnlyList<QemuRefreshNode> nodes, IReadOnlyList<QemuRefreshGuest> guests,
        IReadOnlyCollection<string> targets, int reservePercent)
    {
        var known = nodes.Where(n => n is { Online: true, MemTotal: > 0 }).ToDictionary(n => n.Name, StringComparer.Ordinal);
        var used = known.ToDictionary(n => n.Key, n => n.Value.MemUsed, StringComparer.Ordinal);
        var queues = guests.GroupBy(g => g.Node, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Queue<QemuRefreshGuest>(g.OrderBy(x => x.VmId))).ToList();
        var moves = new List<QemuRefreshMove>();
        // VMs without room tried since the last placement: when these are all the waiting VMs, nothing moves any more.
        var tried = new HashSet<int>();
        while (queues.Any(q => q.Count > 0))
        {
            foreach (var queue in queues.Where(q => q.Count > 0))
            {
                var guest = queue.Dequeue();
                var possible = targets.Where(t => t != guest.Node && guest.Allowed.Contains(t) && known.ContainsKey(t)).ToList();
                var to = possible.Where(t => Fits(used[t], known[t].MemTotal, guest.Mem, reservePercent))
                    .OrderBy(t => (double)(used[t] + guest.Mem) / known[t].MemTotal).ThenBy(t => t, StringComparer.Ordinal).FirstOrDefault();
                if (to is null && possible.Count == 0)
                {
                    moves.Add(new QemuRefreshMove(guest.VmId, guest.Node, null, QemuRefreshBlock.NoTarget));
                    continue;
                }

                if (to is null)
                {
                    queue.Enqueue(guest);
                    tried.Add(guest.VmId);
                    if (tried.Count < queues.Sum(q => q.Count))
                        continue;
                    // All waiting VMs tried without placement: without room, in the order of their queues.
                    foreach (var left in queues.SelectMany(q => q))
                        moves.Add(new QemuRefreshMove(left.VmId, left.Node, null, QemuRefreshBlock.NoRoom));
                    return moves;
                }

                tried.Clear();
                if (used.TryGetValue(guest.Node, out var atSource))
                    used[guest.Node] = Math.Max(0, atSource - guest.Mem);
                used[to] += guest.Mem;
                moves.Add(new QemuRefreshMove(guest.VmId, guest.Node, to, QemuRefreshBlock.None));
            }
        }

        return moves;
    }

    /// <summary>
    ///     Disks of a VM on an RBD storage (scsi, virtio, sata, ide, efidisk; never unused or cdrom): returned if their total, known, does not
    ///     exceed <paramref name="maxBytes" /> (0: never); a tpmstate on RBD is returned apart (swtpm holds it: restart).
    /// </summary>
    public static QemuCephDisks SmallCephDisks(IReadOnlyList<GuestDisk> disks, IReadOnlySet<string> rbdStorages, long maxBytes)
    {
        var onCeph = disks.Where(d => d.Storage is { } s && rbdStorages.Contains(s) && !d.IsUnused && !d.IsCdrom).ToList();
        var tpm = onCeph.Where(d => d.Key.StartsWith("tpmstate", StringComparison.Ordinal)).ToList();
        var movable = onCeph.Where(d => DiskKeyRegex().IsMatch(d.Key)).ToList();
        var total = movable.Sum(d => d.SizeBytes ?? 0);
        var small = maxBytes > 0 && movable.Count > 0 && movable.All(d => d.SizeBytes is > 0) && total <= maxBytes;
        return new QemuCephDisks(small ? movable : [], small ? total : 0, tpm);
    }

    /// <summary>
    ///     Possible temporary storages for the small disks: shared, non-RBD, accepting disks, active on each online node and
    ///     with room for <paramref name="need" /> bytes; the one with the most free space first.
    /// </summary>
    public static IReadOnlyList<string> TemporaryStorages(IReadOnlyList<StorageSummary> storages, IReadOnlySet<string> rbdStorages,
        IReadOnlyCollection<string> onlineNodes, long need) =>
        storages.Where(s => s is { Shared: true, Active: true } && s.Type != "rbd" && !rbdStorages.Contains(s.Storage)
                            && s.Content.Split(',').Contains("images", StringComparer.Ordinal))
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Where(g => onlineNodes.Count > 0 && onlineNodes.All(n => g.Any(s => s.Node == n)))
            .Select(g => (Storage: g.Key, Free: g.Min(s => s.Total - s.Used)))
            .Where(x => x.Free >= need)
            .OrderByDescending(x => x.Free).ThenBy(x => x.Storage, StringComparer.Ordinal)
            .Select(x => x.Storage).ToList();

    /// <summary>Ceph ready for a migration: not in HEALTH_ERR and no inactive PG; unreadable state: not ready.</summary>
    public static bool CephReady(string? health, IEnumerable<CephPgStateDto> states) =>
        !string.IsNullOrEmpty(health) && health != "HEALTH_ERR"
                                      && states.All(s => s.Count == 0 || s.State.Split('+').Contains("active", StringComparer.Ordinal));

    /// <summary>Origin of an "every VM on Ceph" job: that of the tool and its marker (VMs relaunched afterwards: already done).</summary>
    public static string CephOrigin(string origin, DateTimeOffset reference)
    {
        // Kept to the second, rounded up: never before the launch (a VM relaunched just before does not count as done).
        var seconds = reference.ToUnixTimeSeconds();
        if (DateTimeOffset.FromUnixTimeSeconds(seconds) < reference)
            seconds++;
        return $"{origin}&ceph={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>Marker of an "every VM on Ceph" job read from its origin; null: other mode or other tool.</summary>
    public static DateTimeOffset? CephSince(string? origin) =>
        origin is not null && CephOriginRegex().Match(origin) is { Success: true } match
                           && long.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                               out var seconds) && seconds < 253_402_300_799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    /// <summary>
    ///     Marker of a relaunch in Ceph mode: the last "every VM on Ceph" job of the datacenter, finished without having done everything (failed
    ///     step, stopped, cut by an API restart) and launched less than <paramref name="maxAge" /> ago, lends its own (inherited from an
    ///     earlier job if applicable): the VMs relaunched since are not relaunched a second time. Otherwise null (marker: now).
    /// </summary>
    public static DateTimeOffset? CephReference(IEnumerable<JobDto> jobs, string datacenterId, DateTimeOffset now, TimeSpan maxAge)
    {
        var last = jobs.Where(j => j.Tool == ToolIds.QemuRefresh && j.DatacenterId == datacenterId && CephSince(j.Origin) is not null)
            .MaxBy(j => j.StartedAt);
        return last is { IsFinished: true } && now - last.StartedAt < maxAge
                                             && (last.State is JobState.Cancelled or JobState.Interrupted
                                                 || last.Steps.Any(s => s.State is not (JobState.Ok or JobState.Warning)))
            ? CephSince(last.Origin)
            : null;
    }

    [GeneratedRegex(@"[?&]ceph=(\d{1,12})(?:&|$)")]
    private static partial Regex CephOriginRegex();

    [GeneratedRegex(@"^\d+(\.\d+){1,2}")]
    private static partial Regex UpstreamRegex();

    [GeneratedRegex(@"^(scsi|virtio|sata|ide|efidisk)\d+$")]
    private static partial Regex DiskKeyRegex();
}
