using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     A "Zone by zone" group: the nodes of the same CRUSH location (site, zone), processed together; a node without a location is alone.
/// </summary>
/// <param name="Name">Location ("site/zone", or the site), followed by "(1/2)" when it is split; the name of the node if it is alone.</param>
/// <param name="Nodes">Nodes of the group, by name.</param>
public sealed record ClusterZoneGroup(string Name, IReadOnlyList<string> Nodes);

/// <summary>
///     "Zone by zone" for the whole-cluster maintenance (pure core, tested): the nodes
///     of the same CRUSH location restart together, with a node-by-node fallback, announced before the launch, as soon as the quorum, Ceph, the
///     RAM or the application's entry points cannot hold without the whole group. When in doubt (answer not read), it is no.
/// </summary>
public static class ClusterZoneRules
{
    /// <summary>CRUSH location of a node: "site/zone" if it has a zone, otherwise its site; null: no site (it is alone).</summary>
    public static string? Place(string? site, string? zone) =>
        string.IsNullOrWhiteSpace(site) ? null : string.IsNullOrWhiteSpace(zone) ? site : $"{site}/{zone}";

    /// <summary>
    ///     Groups in processing order: those of the nodes to process, in the order of their first node; a location with more than
    ///     <paramref name="max" /> nodes is split into parts of that size, by name; the HA master's group goes last when the order
    ///     is the suggested one (<paramref name="masterLast" />).
    /// </summary>
    /// <param name="order">Nodes to process (online, not already done), in the chosen order.</param>
    /// <param name="places">Location of each node (<see cref="Place" />); absent or null: alone.</param>
    /// <param name="max">Maximum number of nodes restarted together (at least 2).</param>
    /// <param name="masterLast">HA master when the order is the suggested one; null: the order chosen by the person is kept.</param>
    public static IReadOnlyList<ClusterZoneGroup> Groups(IReadOnlyList<string> order, IReadOnlyDictionary<string, string?> places, int max, string? masterLast = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(places);
        max = Math.Max(2, max);
        var groups = new List<ClusterZoneGroup>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in order)
        {
            if (places.GetValueOrDefault(node) is not { } place)
            {
                groups.Add(new ClusterZoneGroup(node, [node]));
                continue;
            }

            if (!seen.Add(place))
                continue;
            var parts = order.Where(n => places.GetValueOrDefault(n) == place).Order(StringComparer.Ordinal).Chunk(max).ToList();
            groups.AddRange(parts.Select((part, index) => new ClusterZoneGroup(
                parts.Count == 1 ? place : string.Create(CultureInfo.InvariantCulture, $"{place} ({index + 1}/{parts.Count})"), part)));
        }

        if (masterLast is not null && groups.FirstOrDefault(g => g.Nodes.Contains(masterLast, StringComparer.Ordinal)) is { } last)
        {
            groups.Remove(last);
            groups.Add(last);
        }

        return groups;
    }

    /// <summary>
    ///     Does a group go "together"? A single node: no, without a reason (nothing to say). Otherwise the reasons for the node-by-node fallback, in
    ///     this order: it holds all the application's entry points; the quorum would not hold without it (or cannot be read); Ceph refuses
    ///     stopping its OSDs or its monitors together, or could not answer (for a group, not read means no); the RAM elsewhere is not
    ///     enough to drain it all at once.
    /// </summary>
    /// <param name="group">Group.</param>
    /// <param name="holdsEveryEntry">All the application's entry points to this datacenter are in the group.</param>
    /// <param name="quorumBreaks">The quorum would be lost without the group; null: unknown (QDevice unreadable).</param>
    /// <param name="stop">Ceph's answer for the daemons of the group, together; null: no Ceph to ask (never an automatic "yes" with Ceph).</param>
    /// <param name="cephPresent">The cluster has Ceph: its answer is required.</param>
    /// <param name="planFits">The migration plan drains the group all at once.</param>
    public static (bool Together, string? Reason) Verdict(ClusterZoneGroup group, bool holdsEveryEntry, bool? quorumBreaks, CephStopReading? stop, bool cephPresent,
        bool planFits)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group.Nodes.Count < 2)
            return (false, null);
        if (holdsEveryEntry)
            return (false, Format(Messages.Zone_Entry, group.Name));
        if (quorumBreaks != false)
            return (false, Format(quorumBreaks is null ? Messages.Zone_QuorumUnknown : Messages.Zone_Quorum, group.Name));
        if (cephPresent && CephRefusal(group, stop) is { } refusal)
            return (false, refusal);
        return planFits ? (true, null) : (false, Format(Messages.Zone_Ram, group.Name));
    }

    /// <summary>
    ///     Reason why Ceph does not accept stopping the whole group, null if it does: a refusal from the OSDs or the monitors, or an
    ///     answer that was not read (no SSH key, script too old, failed command): for a group, there is no previous behavior to
    ///     preserve, not read means no. The MDS does not count (its step hands it over to a standby, or says so).
    /// </summary>
    public static string? CephRefusal(ClusterZoneGroup group, CephStopReading? stop)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (stop is null)
            return Format(Messages.Zone_CephUnknown, Messages.Maintenance_Ceph_Unreadable);
        CephStopVerdict[] asked = [stop.Osds, stop.Monitors];
        if (asked.Any(v => v.Answer == CephStopAnswer.No))
            return Format(Messages.Zone_CephRefuses, group.Name);
        return asked.FirstOrDefault(v => v.Answer == CephStopAnswer.Unknown) is { } unread
            ? Format(Messages.Zone_CephUnknown, unread.Detail ?? Messages.Maintenance_Ceph_Unreadable)
            : null;
    }

    /// <summary>
    ///     Ceph's answer as is when it refuses stopping the group ("Error EBUSY: …", in English): shown on hover or in the
    ///     detail, never as a reason; null if it does not refuse.
    /// </summary>
    public static string? CephDetail(CephStopReading? stop) =>
        stop is not null && (stop.Osds.Answer == CephStopAnswer.No || stop.Monitors.Answer == CephStopAnswer.No)
            ? CephStopRules.FirstRefusal(stop with { Mds = new CephStopVerdict(CephStopAnswer.Yes, null) })
            : null;

    /// <summary>
    ///     Guard right before restarting a whole group: the guard of a node (<see cref="MaintenancePlanner.DownGuard" />), with the group in
    ///     its place, but stricter. The quorum must hold without all its servers (unknown: blocking); Ceph must be readable, healthy, and
    ///     accept stopping their OSDs and monitors together (not read: blocking, there is no previous behavior to preserve);
    ///     each server must be empty. Blocking: the step waits, notifies, then fails, and no restart of the group is sent.
    /// </summary>
    /// <param name="group">Servers that will restart together.</param>
    /// <param name="quorum">Quorum re-read just now.</param>
    /// <param name="quorumBreaks">The quorum would be lost without the group; null: unknown.</param>
    /// <param name="cephPresent">The cluster has Ceph.</param>
    /// <param name="ceph">Outcome of <see cref="MaintenancePlanner.CephPrecheck" /> on the re-read state, null if it could not be read.</param>
    /// <param name="cephError">Reason why Ceph could not be read.</param>
    /// <param name="stop">Ceph's answer for the daemons of the group; null: not requested or not read.</param>
    /// <param name="running">VMs still running per server of the group.</param>
    public static (MaintenanceCheckStatus Status, string Message) Guard(ClusterZoneGroup group, QuorumDto quorum, bool? quorumBreaks, bool cephPresent,
        (MaintenanceCheckStatus Status, string Message)? ceph, string? cephError, CephStopReading? stop, IReadOnlyDictionary<string, int> running)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(quorum);
        ArgumentNullException.ThrowIfNull(running);
        var held = MaintenancePlanner.QuorumCheck(group.Name, quorum with { NodeLossBreaksQuorum = quorumBreaks }, nodeGoesDown: true);
        var checks = new List<(MaintenanceCheckStatus Status, string Message)> { quorumBreaks is null ? (MaintenanceCheckStatus.Blocking, held.Message) : held };
        if (cephPresent)
        {
            checks.Add(ceph ?? (MaintenanceCheckStatus.Blocking, Format(Messages.Maintenance_Check_CephUnreadable, cephError ?? Messages.Maintenance_Ceph_Unreadable)));
            // Ceph is only asked when the rest passes (one more refusal would tell nothing new): its answer is then required.
            if (quorumBreaks == false && ceph is { Status: not MaintenanceCheckStatus.Blocking })
                checks.Add(CephRefusal(group, stop) is { } refusal
                    ? (MaintenanceCheckStatus.Blocking, CephDetail(stop) is { } detail ? $"{refusal} ({detail.TrimEnd('.')})" : refusal)
                    : (MaintenanceCheckStatus.Ok, Format(Messages.Maintenance_CephStop_Ok, group.Name)));
        }

        checks.AddRange(running.Where(r => r.Value > 0).OrderBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => (MaintenanceCheckStatus.Blocking, Format(Messages.Zone_NotEmpty, r.Key, r.Value))));
        return (checks.Max(c => c.Status), string.Join(" ", checks.Select(c => c.Message.TrimEnd().EndsWith('.') ? c.Message.TrimEnd() : $"{c.Message.TrimEnd()}.")));
    }

    /// <summary>
    ///     Group verdict recomputed at launch, compared with the one the person saw (<see cref="ClusterUpdateRequest.ZonesSeen" />): null
    ///     if the same servers restart together (same "together" groups, in the same order). A fallback where only the reason changes,
    ///     or nothing seen and nothing "together" (unreadable plan: the actions of a job without the option), do not refuse. Otherwise the refusal,
    ///     with the current verdict, one group per line: never a "together" group that was not shown as such, nor the reverse.
    /// </summary>
    /// <param name="seen">Groups seen before launching.</param>
    /// <param name="now">Groups from the preview recomputed at launch.</param>
    public static string? Changed(IReadOnlyList<ClusterZoneDto> seen, IReadOnlyList<ClusterZoneDto> now)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(now);
        static IEnumerable<(string Name, string Nodes)> Together(IReadOnlyList<ClusterZoneDto> zones) =>
            zones.Where(z => z is { Together: true, Nodes.Count: > 1 }).Select(z => (z.Name, string.Join('+', z.Nodes)));
        if (Together(seen).SequenceEqual(Together(now)))
            return null;
        var lines = now.Where(z => z.Nodes.Count > 1).Select(z => Format(Messages.Zone_Group, z.Name,
            z.Together ? Messages.Zone_Together : z.Reason is { } reason ? Format(Messages.Zone_OneByOneReason, reason) : Messages.Zone_OneByOne)).ToList();
        return Format(Messages.Zone_Changed, ObjectList.Block(lines.Count > 0 ? lines : [Messages.Zone_OneByOne]));
    }

    private static string Format(string format, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, format, arguments);
}
