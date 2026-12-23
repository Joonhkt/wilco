using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     "Edit" and "Remove from Proxmox" for a storage (Storage tab of the datacenter, pure core, tested, shared by front end and API):
///     configuration read (GET /storage/{id}), PUT /storage/{id} form, and refusal as long as VM disks or ISOs in a drive
///     are on it (PO: refusal with the list of VMs, never "warn and continue"). Removing erases nothing: the declaration only.
/// </summary>
public static class StorageEditRules
{
    /// <summary>VMs named in a refusal; beyond that: "and N others".</summary>
    private const int NamedVms = 2;

    /// <summary>Contents accepted by a Proxmox type, in display order.</summary>
    public static IReadOnlyList<string> ContentsOf(string type) => type switch
    {
        "nfs" => StorageAddRules.ContentsFor(StorageAddType.Nfs),
        "cifs" => StorageAddRules.ContentsFor(StorageAddType.Cifs),
        "dir" or "btrfs" => StorageAddRules.ContentsFor(StorageAddType.Dir),
        "glusterfs" => ["images", "iso", "backup", "vztmpl", "snippets"],
        "cephfs" => StorageAddRules.ContentsFor(StorageAddType.CephFs),
        "lvmthin" or "lvm" or "zfspool" or "rbd" => ["images", "rootdir"],
        "iscsi" or "zfs" or "iscsidirect" => ["images"],
        "pbs" => ["backup"],
        "esxi" => ["import"],
        _ => []
    };

    /// <summary>Types that are always shared (mounted the same way on each node), whatever "shared" says.</summary>
    private static bool AlwaysShared(string type) => type is "nfs" or "cifs" or "cephfs" or "rbd" or "pbs" or "iscsi" or "zfs" or "iscsidirect" or "esxi";

    /// <summary>Configuration read (GET /storage/{id}, values as text): what can be changed, what is read, and what is on it.</summary>
    public static StorageEditFormDto Read(string id, IReadOnlyDictionary<string, string> config, IReadOnlyList<string> clusterNodes, IReadOnlyList<StorageUseDto> uses)
    {
        ArgumentNullException.ThrowIfNull(config);
        var type = config.GetValueOrDefault("type") ?? "";
        return new StorageEditFormDto
        {
            Id = id, Type = type, Target = Target(config), AllowedContent = ContentsOf(type), ClusterNodes = clusterNodes, Uses = uses,
            Shared = AlwaysShared(type) || config.GetValueOrDefault("shared") == "1",
            Content = Split(config.GetValueOrDefault("content")).Where(c => c != "none").ToList(),
            Nodes = Split(config.GetValueOrDefault("nodes")).Order(StringComparer.Ordinal).ToList(),
            Enabled = config.GetValueOrDefault("disable") is not ("1" or "true"),
            Retention = Retention(config.GetValueOrDefault("prune-backups"))
        };
    }

    /// <summary>
    ///     Disabled storages (GET /storage, "disable=1"): Proxmox removes them from /cluster/resources, the Storage tab adds them so
    ///     that they can be re-enabled ("Edit") or removed. Node: those of "nodes", empty for the whole cluster.
    /// </summary>
    public static IReadOnlyList<StorageSummary> Disabled(string datacenterId, IEnumerable<IReadOnlyDictionary<string, string>> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        return
        [
            .. configs
                .Where(c => c.GetValueOrDefault("disable") is "1" or "true" && c.GetValueOrDefault("storage") is { Length: > 0 })
                .Select(c => new StorageSummary
                {
                    DatacenterId = datacenterId, Storage = c["storage"], Node = string.Join(", ", Split(c.GetValueOrDefault("nodes"))),
                    Type = c.GetValueOrDefault("type") ?? "", Shared = AlwaysShared(c.GetValueOrDefault("type") ?? "") || c.GetValueOrDefault("shared") == "1",
                    Content = string.Join(',', Split(c.GetValueOrDefault("content")).Where(x => x != "none")), Target = Target(c)
                })
                .OrderBy(s => s.Storage, StringComparer.Ordinal)
        ];
    }

    /// <summary>Where the data is, in plain words (read-only): server and share, folder, pool…</summary>
    public static string? Target(IReadOnlyDictionary<string, string> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string? Get(string key) => config.GetValueOrDefault(key) is { Length: > 0 } value ? value : null;
        return config.GetValueOrDefault("type") switch
        {
            "nfs" => $"{Get("server")}:{Get("export")}",
            "cifs" => $"//{Get("server")}/{Get("share")}{Get("subdir")}",
            "pbs" => $"{Get("server")}:{Get("datastore")}" + (Get("namespace") is { } ns ? $"/{ns}" : ""),
            "dir" or "btrfs" => Get("path"),
            "lvmthin" => $"{Get("vgname")}/{Get("thinpool")}",
            "lvm" => Get("vgname"),
            "zfspool" => Get("pool"),
            "rbd" => Get("pool") is { } pool ? $"{pool}{(Get("monhost") is { } mon ? $" ({mon})" : "")}" : null,
            "cephfs" => Get("fs-name") ?? "cephfs",
            "iscsi" => $"{Get("portal")} {Get("target")}",
            _ => Get("server") ?? Get("path") ?? Get("pool")
        };
    }

    /// <summary>
    ///     Warning (null: none) when the action stops scheduled backups that write here: removal (<paramref name="request" />
    ///     null), disabling or removal of the "backup" content. The action is still allowed.
    /// </summary>
    public static string? BackupJobsWarning(StorageEditFormDto current, StorageEditRequest? request)
    {
        ArgumentNullException.ThrowIfNull(current);
        var stops = request is null || !request.Enabled || !request.Content.Contains("backup", StringComparer.Ordinal);
        return stops ? BackupJobsWarning(current.BackupJobs) : null;
    }

    /// <summary>Removal warning: these scheduled backups will fail (null: none).</summary>
    public static string? BackupJobsWarning(IReadOnlyList<string> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.Count == 0 ? null : F(Messages.StorageEdit_BackupJobsWarning, ObjectList.Block(jobs));
    }

    /// <summary>"prune-backups" read: one of the simple choices, "keep everything" if missing, otherwise <see cref="StorageRetention.Custom" />.</summary>
    public static string Retention(string? pruneBackups)
    {
        if (string.IsNullOrWhiteSpace(pruneBackups) || pruneBackups.Trim() == "keep-all=1")
            return StorageRetention.KeepAll;
        var normalized = string.Join(',', Split(pruneBackups).Order(StringComparer.Ordinal));
        return StorageRetention.Choices.FirstOrDefault(c => c != StorageRetention.KeepAll
                                                            && string.Join(',', Split(c).Order(StringComparer.Ordinal)) == normalized) ?? StorageRetention.Custom;
    }

    /// <summary>"prune-backups" value of a choice (null: nothing to write).</summary>
    public static string? PruneValue(string retention) => retention switch
    {
        StorageRetention.KeepAll => "keep-all=1",
        StorageRetention.Custom => null,
        _ => retention
    };

    /// <summary>
    ///     The global "ISO: storage" setting (a name, without datacenter) designates this storage: same name, and no other datacenter has a
    ///     storage of that name. Another unreadable datacenter (null) counts as having it: the setting stays, rather than cutting off another one.
    /// </summary>
    /// <param name="configured">Value of the setting.</param>
    /// <param name="id">Removed storage.</param>
    /// <param name="otherDatacenters">Names of the storages of each other datacenter (null: unreadable).</param>
    public static bool IsoSettingFollows(string? configured, string id, IEnumerable<IReadOnlyCollection<string>?> otherDatacenters)
    {
        ArgumentNullException.ThrowIfNull(otherDatacenters);
        return string.Equals(configured?.Trim(), id, StringComparison.Ordinal) && otherDatacenters.All(o => o is not null && !o.Contains(id, StringComparer.Ordinal));
    }

    /// <summary>
    ///     What the change would break, one sentence per refused action: "VM disks" or "Containers" content removed with disks
    ///     of that type on it, "ISO" removed with an ISO in a drive, node removed whose VMs have a disk here, disabling with a
    ///     disk or an ISO on it (powered-off VMs included: Proxmox no longer mounts the storage).
    /// </summary>
    public static IReadOnlyList<string> Refusals(StorageEditFormDto current, StorageEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        var refusals = new List<string>();
        var withDisks = current.Uses.Where(u => u.Disks.Count > 0).ToList();
        if (Removed(current.Content, request.Content, "images") && withDisks.Where(u => !u.IsContainer).ToList() is { Count: > 0 } vms)
            refusals.Add(F(Messages.StorageEdit_ContentRefused, Messages.StorageContent_Images, Names(vms)));
        if (Removed(current.Content, request.Content, "rootdir") && withDisks.Where(u => u.IsContainer).ToList() is { Count: > 0 } cts)
            refusals.Add(F(Messages.StorageEdit_ContentRefused, Messages.StorageContent_Rootdir, Names(cts)));
        if (Removed(current.Content, request.Content, "iso") && current.Uses.Where(u => u.Drives.Count > 0).ToList() is { Count: > 0 } drives)
            refusals.Add(F(Messages.StorageEdit_IsoRefused, Names(drives)));

        var before = Effective(current.Nodes, current.ClusterNodes);
        var after = Effective(request.Nodes, current.ClusterNodes);
        foreach (var node in before.Where(n => !after.Contains(n)).Order(StringComparer.Ordinal))
        {
            if (current.Uses.Where(u => u.Node == node).ToList() is { Count: > 0 } onNode)
                refusals.Add(F(Messages.StorageEdit_NodeRefused, node, Names(onNode)));
        }

        if (current.Enabled && !request.Enabled && current.Uses.Count > 0)
            refusals.Add(F(Messages.StorageEdit_DisableRefused, Names(current.Uses)));
        return refusals;
    }

    /// <summary>Invalid request (null: valid): content empty or outside the type, unknown node, unknown retention, then the first refusal.</summary>
    public static string? Validate(StorageEditFormDto current, StorageEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        if (FixedContent(current) is null && ProxmoxValidator.StorageContents(request.Content, current.AllowedContent) is { } content)
            return content;
        if (request.Nodes.FirstOrDefault(n => !current.ClusterNodes.Contains(n, StringComparer.Ordinal)) is { } unknown)
            return F(Messages.StorageAdd_UnknownNode, unknown);
        if (request.Retention != StorageRetention.Custom && !StorageRetention.Choices.Contains(request.Retention, StringComparer.Ordinal))
            return Messages.StorageAdd_Retention;
        return Refusals(current, request) is [var first, ..] ? first : null;
    }

    /// <summary>
    ///     PUT /storage/{id} form: content (except for a fixed-content type), nodes (all ticked or none: "delete=nodes"), enabled
    ///     ("disable=1" or "delete=disable"), retention if backups are a content and the choice is not "set elsewhere".
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(StorageEditFormDto current, StorageEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>>();
        var deletes = new List<string>();
        if (FixedContent(current) is null)
            form.Add(new("content", string.Join(',', current.AllowedContent.Where(request.Content.Contains))));
        var nodes = request.Nodes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (nodes.Count == 0 || current.ClusterNodes.All(nodes.Contains))
            deletes.Add("nodes");
        else
            form.Add(new("nodes", string.Join(',', nodes)));
        if (request.Enabled)
            deletes.Add("disable");
        else
            form.Add(new("disable", "1"));
        var backups = FixedContent(current) == "backup" || request.Content.Contains("backup");
        if (backups && request.Retention != current.Retention && PruneValue(request.Retention) is { } prune)
            form.Add(new("prune-backups", prune));
        if (deletes.Count > 0)
            form.Add(new("delete", string.Join(',', deletes)));
        return form;
    }

    /// <summary>Action code: enable or disable if it changes, otherwise edit.</summary>
    public static string AuditAction(StorageEditFormDto current, StorageEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        return current.Enabled == request.Enabled ? AuditActions.StorageEdit : request.Enabled ? AuditActions.StorageEnable : AuditActions.StorageDisable;
    }

    /// <summary>
    ///     VMs and containers that have a disk (cloud-init included) or an ISO in a drive on this storage, according to their configuration; a
    ///     drive without an ISO or a disk of another storage does not count.
    /// </summary>
    public static IReadOnlyList<StorageUseDto> Uses(string storage,
        IEnumerable<(int VmId, string Name, string Node, bool IsContainer, bool Running, IEnumerable<GuestDisk> Disks)> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var uses = new List<StorageUseDto>();
        foreach (var guest in guests)
        {
            var here = guest.Disks.Where(d => string.Equals(d.Storage, storage, StringComparison.Ordinal)).ToList();
            var disks = here.Where(d => !d.IsCdrom || d.IsCloudInit).Select(d => d.Key).Order(StringComparer.Ordinal).ToList();
            var drives = here.Where(d => d is { IsCdrom: true, IsCloudInit: false }).Select(d => d.Key).Order(StringComparer.Ordinal).ToList();
            if (disks.Count + drives.Count > 0)
                uses.Add(new StorageUseDto
                {
                    VmId = guest.VmId, Name = guest.Name, Node = guest.Node, IsContainer = guest.IsContainer, Running = guest.Running, Disks = disks, Drives = drives
                });
        }

        return [.. uses.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.VmId)];
    }

    /// <summary>"Remove from Proxmox" refused as long as a VM has a disk or an ISO on it (null: allowed).</summary>
    public static string? RemovalRefusal(string storage, IReadOnlyList<StorageUseDto> uses)
    {
        ArgumentNullException.ThrowIfNull(uses);
        return uses.Count == 0 ? null : F(Messages.StorageRemove_Refused, storage, Names(uses));
    }

    /// <summary>"web-01, db-02 and 10 others": two names, then the count.</summary>
    public static string Names(IReadOnlyCollection<StorageUseDto> uses)
    {
        ArgumentNullException.ThrowIfNull(uses);
        // Two VMs with the same name count as two: "and N others" counts the VMs, not the names.
        var named = uses.Select(u => u.Name).Distinct(StringComparer.Ordinal).Take(NamedVms).ToList();
        var others = uses.Count(u => !named.Contains(u.Name, StringComparer.Ordinal));
        var shown = string.Join(", ", named);
        return others == 0 ? shown : F(Messages.StorageUse_More, shown, others);
    }

    /// <summary>Content imposed by the type (PBS: backup, iSCSI: images or none, unknown type without a content list): never changed here.</summary>
    private static string? FixedContent(StorageEditFormDto current) => current.Type switch
    {
        "pbs" => "backup",
        "iscsi" or "zfs" or "iscsidirect" or "esxi" => "fixed",
        _ => current.AllowedContent.Count == 0 ? "fixed" : null
    };

    private static bool Removed(IReadOnlyList<string> before, IReadOnlyList<string> after, string content) =>
        before.Contains(content, StringComparer.Ordinal) && !after.Contains(content, StringComparer.Ordinal);

    /// <summary>Nodes where the storage exists: the list, or the whole cluster if it is empty.</summary>
    private static HashSet<string> Effective(IReadOnlyList<string> nodes, IReadOnlyList<string> cluster) =>
        new(nodes.Count == 0 ? cluster : nodes, StringComparer.Ordinal);

    private static IEnumerable<string> Split(string? value) =>
        TextRules.CommaList(value);
}
