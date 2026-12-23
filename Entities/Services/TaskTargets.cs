using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Nature of a task's target: what its link leads to.</summary>
public enum TaskTargetKind
{
    /// <summary>VM QEMU (types qm…).</summary>
    Vm,

    /// <summary>Conteneur LXC (types vz…, sauf vzdump).</summary>
    Container,

    /// <summary>VM or container, without being able to tell from the type (vzdump, HA migration).</summary>
    Guest,

    /// <summary>Service of a node (srvstart…): Services tab of the node.</summary>
    Service,

    /// <summary>Storage of a node (download, image): Storage tab of the node.</summary>
    Storage,

    /// <summary>Disk or local storage to create (ZFS, LVM…): Disks tab of the node.</summary>
    Disk,

    /// <summary>Ceph OSD, monitor or pool: Ceph page of the datacenter.</summary>
    Ceph,

    /// <summary>Datastore of a PBS server (backup, GC, verification, prune, sync).</summary>
    Datastore,

    /// <summary>Other target of a PBS task: the server page.</summary>
    Pbs
}

/// <summary>Target of a task: displayed label, page the link leads to, Bootstrap icon and title (hover).</summary>
public sealed record TaskTarget(TaskTargetKind Kind, string Label, string Href, string Icon, string Title);

/// <summary>
///     Links of a Proxmox or PBS task to the pages of the application (pure core, tested): its target (VM, container, service, storage,
///     disk, Ceph, PBS datastore…) from its type and the identifier of the UPID, its node and its datacenter (or PBS server). A task
///     without a target (package list, backup of a whole node) or with an unknown target has no target link.
/// </summary>
public static class TaskTargets
{
    private static readonly HashSet<string> _ServiceTypes = new(StringComparer.Ordinal) { "srvstart", "srvstop", "srvrestart", "srvreload" };

    private static readonly HashSet<string> _StorageTypes = new(StringComparer.Ordinal) { "download", "imgcopy", "imgdel" };

    private static readonly HashSet<string> _DiskTypes = new(StringComparer.Ordinal)
    {
        "zfscreate", "lvmcreate", "lvmthincreate", "dircreate", "wipedisk", "diskinit", "lvmremove"
    };

    // Container types that do not start with "vz".
    private static readonly HashSet<string> _ContainerTypes = new(StringComparer.Ordinal) { "move_volume", "resize" };

    // PBS tasks on a datastore: the identifier starts with the datastore ("backups:vm-100", "backups:v-weekly").
    private static readonly HashSet<string> _DatastoreTypes = new(StringComparer.Ordinal)
    {
        "backup", "reader", "garbage_collection", "verify", "verificationjob", "verify_group", "verify_snapshot", "prune", "prunejob"
    };

    // Sync: "remote:datastore remote:datastore local:namespace:job".
    private static readonly HashSet<string> _SyncTypes = new(StringComparer.Ordinal) { "sync", "syncjob" };

    /// <summary>Target of the task and its page; null without a target or for an unknown target (displayed as is).</summary>
    public static TaskTarget? Of(TaskDto task)
    {
        var id = task.TargetId?.Trim();
        if (string.IsNullOrEmpty(id))
            return null;
        return task.EndpointKind == EndpointKind.Pbs ? OfPbs(task, DecodeWorkerId(id)) : OfPve(task, id);
    }

    /// <summary>Page of the task's datacenter, or of the PBS server.</summary>
    public static string EndpointHref(TaskDto task) =>
        task.EndpointKind == EndpointKind.Pbs ? AppLinks.Pbs(task.DatacenterId) : AppLinks.Datacenter(task.DatacenterId);

    /// <summary>Title (hover) of the link to the datacenter or the PBS server.</summary>
    public static string EndpointTitle(TaskDto task) => string.Format(CultureInfo.CurrentCulture,
        task.EndpointKind == EndpointKind.Pbs ? Messages.TaskTarget_PbsServer : Messages.TaskTarget_Datacenter, task.DatacenterName);

    /// <summary>Page of the task's node (a PBS server has only one node: its page); null if the node is unknown.</summary>
    public static string? NodeHref(TaskDto task) =>
        string.IsNullOrWhiteSpace(task.Node) ? null
        : task.EndpointKind == EndpointKind.Pbs ? AppLinks.Pbs(task.DatacenterId)
        : AppLinks.Node(task.DatacenterId, task.Node);

    /// <summary>Title (hover) of the link to the node.</summary>
    public static string NodeTitle(TaskDto task) => task.EndpointKind == EndpointKind.Pbs
        ? EndpointTitle(task)
        : string.Format(CultureInfo.CurrentCulture, Messages.TaskTarget_Node, task.Node);

    /// <summary>
    ///     Readable identifier of a PBS task: PBS escapes some characters in the UPID ("\x3a" for ":", "\x2d" for
    ///     "-"); invalid sequences stay as is.
    /// </summary>
    public static string DecodeWorkerId(string workerId)
    {
        if (!workerId.Contains("\\x", StringComparison.Ordinal))
            return workerId;
        var text = new StringBuilder(workerId.Length);
        for (var i = 0; i < workerId.Length; i++)
        {
            if (workerId[i] == '\\' && i + 3 < workerId.Length && workerId[i + 1] == 'x'
                && int.TryParse(workerId.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                text.Append((char)code);
                i += 3;
            }
            else
                text.Append(workerId[i]);
        }

        return text.ToString();
    }

    private static TaskTarget? OfPve(TaskDto task, string id)
    {
        var type = task.Type;
        var dc = task.DatacenterId;
        if (type.StartsWith("ceph", StringComparison.Ordinal))
            return new TaskTarget(TaskTargetKind.Ceph, id, AppLinks.Ceph(dc), "bi-database", F(Messages.TaskTarget_Ceph, id, task.DatacenterName));
        if (string.IsNullOrWhiteSpace(task.Node))
            return GuestOf(task, id);
        if (_ServiceTypes.Contains(type))
            return new TaskTarget(TaskTargetKind.Service, id, AppLinks.Node(dc, task.Node, "services"), "bi-gear", F(Messages.TaskTarget_Service, id, task.Node));
        if (_StorageTypes.Contains(type))
        {
            // "storage:path" volume (deletion of an image): the storage alone leads to the page.
            var storage = id.Split(':', 2)[0];
            return new TaskTarget(TaskTargetKind.Storage, id, AppLinks.Node(dc, task.Node, "storage"), "bi-hdd-stack",
                F(Messages.TaskTarget_Storage, storage, task.Node));
        }

        if (_DiskTypes.Contains(type))
            return new TaskTarget(TaskTargetKind.Disk, id, AppLinks.Node(dc, task.Node, "disks"), "bi-device-hdd", F(Messages.TaskTarget_Disk, id, task.Node));
        return GuestOf(task, id);
    }

    /// <summary>Numeric identifier (VMID): the page of the VM or container; otherwise no link.</summary>
    private static TaskTarget? GuestOf(TaskDto task, string id)
    {
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) || vmId <= 0)
            return null;
        var kind = task.Type.StartsWith("qm", StringComparison.Ordinal) ? TaskTargetKind.Vm
            : task.Type != "vzdump" && (task.Type.StartsWith("vz", StringComparison.Ordinal) || _ContainerTypes.Contains(task.Type)) ? TaskTargetKind.Container
            : TaskTargetKind.Guest;
        var (icon, title) = kind switch
        {
            TaskTargetKind.Vm => ("bi-pc-display", Messages.TaskTarget_Vm),
            TaskTargetKind.Container => ("bi-box", Messages.TaskTarget_Container),
            _ => ("bi-pc-display", Messages.TaskTarget_Guest)
        };
        // The VM name when the inventory gives it ("web-demo1"), its number in the tooltip.
        return new TaskTarget(kind, task.TargetName ?? id, AppLinks.Guest(task.DatacenterId, vmId), icon, F(title, id));
    }

    private static TaskTarget OfPbs(TaskDto task, string id)
    {
        var parts = id.Split(':');
        var store = _SyncTypes.Contains(task.Type) && parts.Length >= 3 ? parts[2]
            : _DatastoreTypes.Contains(task.Type) ? parts[0]
            : null;
        if (string.IsNullOrEmpty(store))
            return new TaskTarget(TaskTargetKind.Pbs, id, AppLinks.Pbs(task.DatacenterId), "bi-archive", F(Messages.TaskTarget_Pbs, id, task.DatacenterName));

        // Backup or read: the group after the datastore ("backups · vm-100"); otherwise the datastore alone.
        var label = task.Type is "backup" or "reader" && parts.Length > 1 && parts[1].Length > 0 ? $"{store} · {string.Join(':', parts[1..])}" : store;
        return new TaskTarget(TaskTargetKind.Datastore, label, AppLinks.Pbs(task.DatacenterId, store), "bi-database",
            F(Messages.TaskTarget_Datastore, store, task.DatacenterName));
    }

}
