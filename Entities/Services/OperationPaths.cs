using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A link of an operation's path: label, page it leads to, Bootstrap icon, title (hover).</summary>
public sealed record PathLink(string Label, string Href, string Icon, string Title);

/// <summary>
///     Path of an operation ("Datacenter A › pve-node-11 › 990113"): datacenter (or PBS server), node if certain, then what was
///     modified (VM, container, service…), each linking to its page.
/// </summary>
public sealed record OperationPathView(PathLink Endpoint, PathLink? Node, IReadOnlyList<PathLink> Targets)
{
    /// <summary>Targets shown by default: the first <paramref name="limit" /> (at least one).</summary>
    public IReadOnlyList<PathLink> Visible(int limit) => [.. Targets.Take(Math.Max(1, limit))];

    /// <summary>Targets beyond the limit ("and 3 others"); 0 if everything is shown.</summary>
    public int More(int limit) => Math.Max(0, Targets.Count - Math.Max(1, limit));
}

/// <summary>
///     Path of an operation (pure core, tested), for a job's page, the task banner and the task menu: read from what the job already
///     carries (origin, "name (VMID)" labels of the steps, UPIDs of the steps, followed tasks, title of a migration), without an
///     extra field. The node is only given if certain: origin page of a node, node of a maintenance, destination of a migration, or a
///     single node for all tasks; never for a job on several VMs (datacenter and VMs are enough). A VM deleted by the job has no link
///     (its page no longer exists).
/// </summary>
public static partial class OperationPaths
{
    private const string DatacenterIcon = "bi-buildings";
    private const string PbsIcon = "bi-archive";
    private const string NodeIcon = "bi-hdd-rack";

    /// <summary>
    ///     Tasks of a same row (bulk action "Start · 5 VMs"): the datacenter of the first, the node if common and there is only one
    ///     target, the targets without duplicates.
    /// </summary>
    public static OperationPathView OfTasks(IReadOnlyList<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count == 0)
            throw new ArgumentException("Au moins une tâche.", nameof(tasks));
        var first = tasks[0];
        var targets = tasks.Select(TaskTargets.Of).OfType<TaskTarget>()
            .DistinctBy(t => t.Href, StringComparer.Ordinal)
            .Select(t => new PathLink(t.Label, t.Href, t.Icon, t.Title)).ToList();
        var nodes = tasks.Select(t => t.Node).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
        PathLink? node = null;
        if (first.EndpointKind == EndpointKind.Pve && nodes.Count == 1 && targets.Count <= 1)
            node = new PathLink(nodes[0], AppLinks.Node(first.DatacenterId, nodes[0]), NodeIcon, NodeTitle(nodes[0]));
        return new OperationPathView(Endpoint(first), node, targets);
    }

    /// <summary>
    ///     Job: its datacenter, the node if certain, then its VMs (origin on a VM page, "name (VMID)" steps, step tasks), in order,
    ///     without duplicates; <paramref name="tasks" /> (followed tasks of the job) gives the name of a VM that does not have it in its
    ///     step.
    /// </summary>
    public static OperationPathView OfJob(JobDto job, IReadOnlyList<TaskDto>? tasks = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        tasks ??= [];
        if (job.Tool == ToolIds.PbsGroups)
            return new OperationPathView(PbsEndpoint(job.DatacenterId, job.DatacenterName), null, []);

        var stepTasks = job.Steps.Select(s => JobRules.StepTask(job, s)).OfType<TaskDto>().ToList();
        var guests = job.Tool == ToolIds.GuestDelete ? [] : Guests(job, stepTasks.Concat(tasks).ToList());
        var node = guests.Count > 1 ? null : NodeOf(job, stepTasks);
        return new OperationPathView(
            DatacenterEndpoint(job.DatacenterId, job.DatacenterName),
            node is null ? null : new PathLink(node, AppLinks.Node(job.DatacenterId, node), NodeIcon, NodeTitle(node)),
            [.. guests.Select(g => GuestLink(job.DatacenterId, g))]);
    }

    /// <summary>Row of the task banner or menu: the job if known, otherwise its tasks.</summary>
    public static OperationPathView? Of(TaskTrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Job is { } job)
            return OfJob(job, entry.Tasks);
        return entry.Tasks.Count > 0 ? OfTasks(entry.Tasks) : null;
    }

    private sealed record Guest(int VmId, string? Name, TaskTargetKind Kind);

    private static List<Guest> Guests(JobDto job, IReadOnlyList<TaskDto> tasks)
    {
        var found = new List<Guest>();

        void Add(int vmId, string? name, TaskTargetKind kind)
        {
            var index = found.FindIndex(g => g.VmId == vmId);
            if (index < 0)
            {
                found.Add(new Guest(vmId, name, kind));
                return;
            }

            var known = found[index];
            found[index] = known with
            {
                Name = known.Name ?? name, Kind = known.Kind == TaskTargetKind.Guest ? kind : known.Kind
            };
        }

        if (job.Origin is { } origin && GuestOriginRegex().Match(origin) is { Success: true } fromOrigin
                                     && int.TryParse(fromOrigin.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var originId) && originId > 0)
            Add(originId, null, TaskTargetKind.Guest);
        foreach (var step in job.Steps)
        {
            // The targeted VM, if the step carries it (in memory only); its name, and the VM of a job read back from the database, come from the label.
            var stepGuest = StepGuest(step.Label);
            if (step.Guest is { VmId: > 0 } target)
                Add(target.VmId, stepGuest is { } named && named.VmId == target.VmId ? named.Name : null, TaskTargetKind.Guest);
            else if (stepGuest is { } fromLabel)
                Add(fromLabel.VmId, fromLabel.Name, TaskTargetKind.Guest);
        }

        foreach (var task in tasks)
        {
            if (TaskTargets.Of(task) is { Kind: TaskTargetKind.Vm or TaskTargetKind.Container or TaskTargetKind.Guest } target
                && int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                Add(id, task.TargetName, target.Kind);
        }

        return found;
    }

    /// <summary>
    ///     Certain node of a job: that of its origin page, that of a maintenance (excluding "the whole cluster"), the destination of a
    ///     migration (title "… vers pve-02"), otherwise the only node of all its tasks; null otherwise.
    /// </summary>
    private static string? NodeOf(JobDto job, IReadOnlyList<TaskDto> stepTasks)
    {
        if (job.Origin is { } origin && NodeOriginRegex().Match(origin) is { Success: true } fromOrigin)
            return Uri.UnescapeDataString(fromOrigin.Groups["node"].Value);
        if (job.Tool == ToolIds.Maintenance)
            return MaintenancePlanner.WizardNode(job.Origin) is { } node && node != MaintenancePlanner.ClusterChoice ? node : null;
        if (job.Tool == ToolIds.Migration)
            return MigrationTargetRegex().Match(job.Title) is { Success: true } target ? target.Groups["node"].Value : null;
        var nodes = stepTasks.Select(t => t.Node).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
        return nodes.Count == 1 ? nodes[0] : null;
    }

    /// <summary>
    ///     VM of a step label: "web-01 (101) …" (bulk action), or a maintenance step with a leading verb ("Ramener db-demo1 (213)",
    ///     "Éteindre … pendant la maintenance") where only the name counts, never the verb (no "Ramener db-demo1" badge). Without reading
    ///     the verbs of a language: a VM or CT name never has a space (DNS name in Proxmox), it is the word stuck to "(n)".
    /// </summary>
    public static (int VmId, string Name)? StepGuest(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        return StepGuestRegex().Match(label) is { Success: true } match
               && int.TryParse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? (id, match.Groups["name"].Value)
            : null;
    }

    private static PathLink GuestLink(string datacenterId, Guest guest)
    {
        var id = guest.VmId.ToString(CultureInfo.InvariantCulture);
        var (icon, title) = guest.Kind switch
        {
            TaskTargetKind.Container => ("bi-box", Messages.TaskTarget_Container),
            TaskTargetKind.Vm => ("bi-pc-display", Messages.TaskTarget_Vm),
            _ => ("bi-pc-display", Messages.TaskTarget_Guest)
        };
        return new PathLink(string.IsNullOrWhiteSpace(guest.Name) ? id : guest.Name, AppLinks.Guest(datacenterId, guest.VmId), icon,
            string.Format(CultureInfo.CurrentCulture, title, id));
    }

    private static PathLink Endpoint(TaskDto task) => task.EndpointKind == EndpointKind.Pbs
        ? PbsEndpoint(task.DatacenterId, task.DatacenterName)
        : DatacenterEndpoint(task.DatacenterId, task.DatacenterName);

    private static PathLink DatacenterEndpoint(string id, string name) =>
        new(name, AppLinks.Datacenter(id), DatacenterIcon, string.Format(CultureInfo.CurrentCulture, Messages.TaskTarget_Datacenter, name));

    private static PathLink PbsEndpoint(string id, string name) =>
        new(name, AppLinks.Pbs(id), PbsIcon, string.Format(CultureInfo.CurrentCulture, Messages.TaskTarget_PbsServer, name));

    private static string NodeTitle(string node) => string.Format(CultureInfo.CurrentCulture, Messages.TaskTarget_Node, node);

    // Page of an origin VM: "/datacenters/{dc}/vms/{vmid}", with possible tab or parameters.
    [GeneratedRegex(@"^/datacenters/[^/?#]+/vms/(?<id>\d{1,9})(?:[/?#]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex GuestOriginRegex();

    // Page of an origin node: "/datacenters/{dc}/nodes/{node}".
    [GeneratedRegex(@"^/datacenters/[^/?#]+/nodes/(?<node>[^/?#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NodeOriginRegex();

    // VM of a step: the first "name (n)" of the label, name without a space, wherever it is ("web-01 (101) pve-01 → pve-03",
    // "Ramener web-01 (101) quand même ?").
    [GeneratedRegex(@"(?:^|\s)(?<name>[^\s()]+) \((?<id>\d{1,9})\)(?=$|[\s?,.:;])", RegexOptions.CultureInvariant)]
    private static partial Regex StepGuestRegex();

    // Destination of a migration in its title, in French or English: "Migration de 3 VM vers pve-02", "Migration of 3 VMs to pve-02, disks
    // moved: 2".
    [GeneratedRegex(@" (?:vers|to) (?<node>[A-Za-z0-9][A-Za-z0-9.-]*)(?:$|,| \()", RegexOptions.CultureInvariant)]
    private static partial Regex MigrationTargetRegex();
}
