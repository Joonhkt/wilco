using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Answer of the check of a function on a node (<see cref="NodeMemberRules.Decide" />).</summary>
public enum NodeAccessVerdict
{
    /// <summary>"All", the whole datacenter, or the node member of one of its object groups.</summary>
    Allowed,

    /// <summary>Nothing of the person in this datacenter: unknown to them (404).</summary>
    DatacenterHidden,

    /// <summary>Node member elsewhere in this datacenter, not this one: unknown to them (404), nothing is revealed.</summary>
    NodeHidden,

    /// <summary>They see this node (or the datacenter, without a node member) but do not have the function on it (403, as before).</summary>
    Denied
}

/// <summary>
///     Node member of an object group (pure core): it opens the pages and actions of this node only; no VM, and nothing
///     that applies to the whole cluster (corosync, HA, global Ceph: the whole datacenter). A person without a node member is treated as before.
/// </summary>
public static class NodeMemberRules
{
    /// <summary>Check of <paramref name="function" /> on the node; <paramref name="read" />: scope of "See the infrastructure".</summary>
    public static NodeAccessVerdict Decide(AccessScope function, AccessScope read, string datacenterId, string node)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(read);
        if (function.CoversNode(datacenterId, node))
            return NodeAccessVerdict.Allowed;
        if (!read.TouchesDatacenter(datacenterId) && !function.TouchesDatacenter(datacenterId))
            return NodeAccessVerdict.DatacenterHidden;
        if (read.CoversNode(datacenterId, node))
            return NodeAccessVerdict.Denied;
        return read.HasNodeIn(datacenterId) || function.HasNodeIn(datacenterId) ? NodeAccessVerdict.NodeHidden : NodeAccessVerdict.Denied;
    }

    /// <summary>
    ///     Maintenance wizard on screen, as the API checks it: the whole datacenter; otherwise the chosen node if it is a member of one of
    ///     their groups (none chosen: a node member in this datacenter); the whole cluster requires the whole datacenter.
    /// </summary>
    public static bool MayMaintain(AccessScope maintain, string datacenterId, string? node)
    {
        ArgumentNullException.ThrowIfNull(maintain);
        return maintain.CoversDatacenter(datacenterId)
               || (string.IsNullOrEmpty(node) ? maintain.HasNodeIn(datacenterId) : node != MaintenancePlanner.ClusterChoice && maintain.CoversNode(datacenterId, node));
    }

    /// <summary>
    ///     Apply the network of a node: the whole datacenter, or the node member of which ALL the VMs (templates aside) belong to the
    ///     person (<paramref name="guests" />: scope of "Start / stop", they could cut them off themselves); otherwise the reload
    ///     would cut off other people's VMs: whole datacenter required.
    /// </summary>
    public static bool MayApplyNetwork(AccessScope maintain, AccessScope guests, string datacenterId, string node, IEnumerable<GuestSummary> all)
    {
        ArgumentNullException.ThrowIfNull(maintain);
        ArgumentNullException.ThrowIfNull(guests);
        return maintain.CoversDatacenter(datacenterId)
               || (maintain.CoversNode(datacenterId, node)
                   && all.Where(g => g.Node == node && !g.IsTemplate).All(g => guests.CoversGuest(datacenterId, g.VmId, g.Pool)));
    }

    /// <summary>Node that carries the OSD (host of the OSD, otherwise its Ceph host), as the action finds it; null if Ceph does not know it.</summary>
    public static string? OsdNode(CephOverviewDto overview, int osdId)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return overview.Hosts.SelectMany(h => h.Osds.Where(o => o.Id == osdId).Select(o => o.Host ?? h.Name)).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
    }

    /// <summary>Nodes of the datacenter that the person sees: all with the whole datacenter, otherwise their member nodes (none without a node).</summary>
    public static IReadOnlyList<string> Nodes(AccessScope read, string datacenterId, IEnumerable<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(read);
        return [.. nodes.Where(n => read.CoversNode(datacenterId, n))];
    }

    /// <summary>VMs of a node shown on its page: all with the whole datacenter, otherwise those the person already sees (none through the node).</summary>
    public static IReadOnlyList<GuestSummary> Guests(AccessScope read, string datacenterId, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.CoversDatacenter(datacenterId) ? [.. guests] : read.Filter(guests);
    }

    /// <summary>
    ///     Tasks of a node: all with the whole datacenter; otherwise those of a VM they do not see (or unknown) are hidden, the others
    ///     (tasks of the node itself) remain.
    /// </summary>
    public static IReadOnlyList<TaskDto> Tasks(AccessScope read, string datacenterId, IEnumerable<TaskDto> tasks, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.CoversDatacenter(datacenterId))
            return [.. tasks];
        var pools = guests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Pool);
        // "108@nas" (removal of an image of a VM on a storage): VM 108, hidden like the others.
        return [.. tasks.Where(t => !int.TryParse(t.TargetId?.Split('@')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                                    || (pools.TryGetValue(vmId, out var pool) && read.CoversGuest(datacenterId, vmId, pool)))];
    }

    /// <summary>
    ///     Tasks read from Proxmox before the mask: <paramref name="shown" /> with the whole datacenter, otherwise <paramref name="max" />
    ///     (bound of the setting) so that the count shown only counts their tasks, never the hidden ones.
    /// </summary>
    public static int TaskReadCount(AccessScope read, string datacenterId, int shown, int max)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read.CoversDatacenter(datacenterId) ? shown : Math.Max(shown, max);
    }

    /// <summary>
    ///     "View the operation" of a task: only to a job they can read; the task remains, without a link or operation number (which is
    ///     one). A number without a linked job (set by task numbering) cannot be verified: removed too.
    /// </summary>
    public static IReadOnlyList<TaskDto> JobLinks(IEnumerable<TaskDto> tasks, Func<string, bool> readable)
    {
        ArgumentNullException.ThrowIfNull(readable);
        return [.. tasks.Select(t => t.JobId is { } id && readable(id) ? t : t with { JobId = null, JobTitle = null, OperationNumber = null })];
    }

    /// <summary>
    ///     Raw texts of a task (end status, target, description) without nodes, addresses or VMs outside their scope (the output
    ///     of a "Node shell" names neither the node nor its IP). Task of another person: never a link to their job (environment title),
    ///     which they cannot read; if it named what is hidden from them (clone of a shared template), without its author either.
    /// </summary>
    public static TaskDto TaskText(TaskDto task, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return task;
        var foreign = mask.Names(task.ExitStatus) || mask.Names(task.TargetName) || mask.Names(task.Description) || mask.Names(task.JobTitle);
        return task with
        {
            // Node of an old task of their VM (before a migration) outside their scope: "another node".
            Node = mask.Text(task.Node), ExitStatus = mask.TextOrNull(task.ExitStatus), TargetName = mask.TextOrNull(task.TargetName), Description = mask.TextOrNull(task.Description),
            JobId = null, JobTitle = null, OperationNumber = null, UpidText = UpidText(task.Upid, mask) is var shown && shown != task.Upid ? shown : null,
            RequestedBy = foreign && task.RequestedBy is not null ? Messages.Mask_OtherPerson : task.RequestedBy, RequestedById = foreign ? null : task.RequestedById
        };
    }

    /// <summary>
    ///     UPID shown, never the key (the log is always read by the actual UPID): its node masked like the rest, the Proxmox account that
    ///     launched it removed ("UPID:node:pid:start:time:type:id:account:").
    /// </summary>
    public static string UpidText(string upid, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(upid);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return upid;
        var parts = upid.Split(':');
        if (parts.Length < 8 || parts[0] != "UPID")
            return mask.Text(upid);
        parts[1] = mask.Text(parts[1]);
        parts[7] = "-";
        return string.Join(':', parts);
    }

    /// <summary>Log of a task: each line and the end status masked like <see cref="TaskText" />.</summary>
    public static TaskLogDto LogText(TaskLogDto log, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(mask);
        return mask.IsEmpty ? log : log with { Lines = [.. log.Lines.Select(mask.Text)], ExitStatus = mask.TextOrNull(log.ExitStatus) };
    }

    /// <summary>
    ///     Address of the Proxmox interface for the console of a VM: the entry URL, unless it names a masked node; then
    ///     the same URL on the address of the VM node (<paramref name="hostIp" />), or null (no link) if that one is missing or masked too.
    /// </summary>
    public static string? ConsoleEntry(string entryUrl, GuestMask mask, string? hostIp)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (!mask.Names(entryUrl))
            return entryUrl;
        if (string.IsNullOrWhiteSpace(hostIp) || mask.Names(hostIp) || !Uri.TryCreate(entryUrl, UriKind.Absolute, out var entry))
            return null;
        return new UriBuilder(entry) { Host = hostIp }.Uri.ToString();
    }
}
