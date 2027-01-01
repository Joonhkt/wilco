using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Before a restore: configuration of a backup (GET /nodes/{node}/vzdump/extractconfig) and effective rights of the token
///     (GET /access/permissions), in the Proxmox VE format; like the real one, the restore task requires SDN.Use on the zone of each
///     network card and Datastore.AllocateSpace on each target storage.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Privileges of Proxmox VE 8 (and VM.GuestAgent.Audit of PVE 9) given to the simulated token (minus those removed by FAKEPVE_DENY).</summary>
    private static readonly string[] _PvePrivileges =
    [
        "Datastore.Allocate", "Datastore.AllocateSpace", "Datastore.AllocateTemplate", "Datastore.Audit", "Group.Allocate", "Mapping.Audit",
        "Mapping.Use", "Permissions.Modify", "Pool.Allocate", "Pool.Audit", "Realm.Allocate", "Realm.AllocateUser", "SDN.Allocate", "SDN.Audit",
        "SDN.Use", "Sys.Audit", "Sys.Console", "Sys.Incoming", "Sys.Modify", "Sys.PowerMgmt", "Sys.Syslog", "User.Modify", "VM.Allocate",
        "VM.Audit", "VM.Backup", "VM.Clone", "VM.Config.CDROM", "VM.Config.CPU", "VM.Config.Cloudinit", "VM.Config.Disk", "VM.Config.HWType",
        "VM.Config.Memory", "VM.Config.Network", "VM.Config.Options", "VM.Console", "VM.GuestAgent.Audit", "VM.Migrate", "VM.Monitor", "VM.PowerMgmt", "VM.Snapshot",
        "VM.Snapshot.Rollback"
    ];

    /// <summary>Storages written by each started restore (UPID → storages): the Proxmox storage lock.</summary>
    private readonly Dictionary<string, List<string>> _RestoreStorages = new(StringComparer.Ordinal);

    /// <summary>
    ///     One of the storages locked by a restore still running on this node ("can't lock file … got timeout" for the next one), null
    ///     if none. Under lock.
    /// </summary>
    private string? LockedByAnotherRestore(string node, IReadOnlyCollection<string> storages)
    {
        Tick();
        return _Tasks.Where(t => !t.Finished && t.Node == node && t.Type is "qmrestore" or "vzrestore" && _RestoreStorages.ContainsKey(t.Upid))
            .SelectMany(t => _RestoreStorages[t.Upid]).FirstOrDefault(storages.Contains);
    }

    /// <summary>Configuration of each backup made by the application, as it was at the time of the backup.</summary>
    private readonly Dictionary<string, string> _BackupConfigs = new(StringComparer.Ordinal);

    /// <summary>
    ///     GET /access/permissions: path → { privilege: 1 } (propagated, as 0/1 like Proxmox VE), for the requested path; without a path, all
    ///     those where the token has an ACL ("/", and each masked node). The simulated token has everything, except the removed privileges (FAKEPVE_DENY); on
    ///     a masked node (FAKEPVE_MASKED_NODES), only Sys.Modify and Sys.PowerMgmt. A path without any privilege does not appear.
    /// </summary>
    internal Dictionary<string, object?> Permissions(string? path)
    {
        var root = _PvePrivileges.Concat(Options.MappingModify ? ["Mapping.Modify"] : Array.Empty<string>())
            .Except(Denied, StringComparer.Ordinal).ToDictionary(p => p, _ => (object?)1);
        var outsideVms = root.Where(p => !Options.VmsOnlyPrivileges.Contains(p.Key, StringComparer.Ordinal)).ToDictionary(p => p.Key, p => p.Value);
        var masked = Options.MaskedNodes.Select(n => "/nodes/" + n).ToList();
        Dictionary<string, object?> At(string at) =>
            masked.Any(m => at == m || at.StartsWith(m + "/", StringComparison.Ordinal)) ? _MaskedNodePrivileges.ToDictionary(p => p, _ => (object?)1)
            : at == "/vms" || at.StartsWith("/vms/", StringComparison.Ordinal) ? root : outsideVms;

        if (path is { Length: > 0 })
            return At(path) is { Count: > 0 } here ? new Dictionary<string, object?> { [path] = here } : [];
        var all = new Dictionary<string, object?>();
        foreach (var at in (string[])["/", .. masked])
        {
            if (At(at) is { Count: > 0 } here)
                all[at] = here;
        }

        return all;
    }

    /// <summary>Privileges that remain on a masked node (roles set on /nodes, which mask those of /).</summary>
    private static readonly string[] _MaskedNodePrivileges = ["Sys.Modify", "Sys.PowerMgmt"];

    /// <summary>
    ///     GET /nodes/{node}/vzdump/extractconfig: the text of qemu-server.conf (or pct.conf) of the backup, with the
    ///     "#qmdump#map" lines of a VMA archive; unknown archive: 500 like Proxmox.
    /// </summary>
    internal string BackupConfig(string node, string volume)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (KeyRefusesArchive(volume))
                throw new FakePveException(500, KeyRefusalLine);
            if (_BackupConfigs.TryGetValue(volume, out var config))
                return config;
            var backup = _Backups.FirstOrDefault(b => b.VolId == volume);
            // Volume of a PBS storage that the fake Proxmox list does not carry: number read from the volume ("pbs:backup/vm/104/…").
            var vmId = backup?.VmId
                       ?? (IsPbsArchive(volume) && int.TryParse(volume.Split('/').ElementAtOrDefault(2), CultureInfo.InvariantCulture, out var id)
                           ? id
                           : throw new FakePveException(500, $"volume '{volume}' does not exist"));
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId) ?? throw new FakePveException(500, $"unable to extract configuration for {volume}");
            return ConfigText(guest, backup?.Format.StartsWith("vma", StringComparison.Ordinal) == true);
        }
    }

    /// <summary>Text of a configuration: sorted keys "key: value", then the "#qmdump#map" lines of the disks of a VMA archive.</summary>
    private static string ConfigText(FakeGuest guest, bool vma)
    {
        var text = new StringBuilder();
        foreach (var (key, value) in guest.Config.Where(c => c.Key != "digest").OrderBy(c => c.Key, StringComparer.Ordinal))
            text.Append(key).Append(": ").Append(value).Append('\n');
        if (vma && guest.Type == "qemu")
        {
            foreach (var (key, storage, _) in guest.Disks().Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal)))
                text.Append("#qmdump#map:").Append(key).Append(":drive-").Append(key).Append(':').Append(storage).Append(":raw:\n");
        }

        return text.ToString();
    }

    /// <summary>
    ///     Rights required by Proxmox during the restore (after the overwrite): SDN.Use on the zone of each network card ("vlans"
    ///     for vnet20, "localnetwork" for a bridge of the node), Datastore.AllocateSpace on each target storage. Under lock.
    /// </summary>
    private void EnsureRestoreRights(FakeGuest guest, string? storage)
    {
        foreach (var value in guest.Config.Where(c => c.Key.StartsWith("net", StringComparison.Ordinal)).Select(c => c.Value))
        {
            var options = value.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
            if (!options.TryGetValue("bridge", out var bridge))
                continue;
            var zone = SdnVnets().FirstOrDefault(v => Equals(v["vnet"], bridge))?["zone"] as string ?? "localnetwork";
            EnsureAllowed($"/sdn/zones/{zone}/{bridge}{(options.TryGetValue("tag", out var tag) ? "/" + tag : "")}", "SDN.Use");
        }

        foreach (var target in storage is null ? guest.Disks().Select(d => d.Storage).Distinct() : [storage])
            EnsureAllowed($"/storage/{target}", "Datastore.AllocateSpace");
    }

    /// <summary>
    ///     Volume of a PBS storage ("pbs:backup/vm/104/2026-10-17T22:00:00Z"): the fake PBS knows it even if the fake Proxmox backup
    ///     list does not carry it (content read from the PBS server). Under lock.
    /// </summary>
    /// <summary>Restore of a PBS backup of a VM unknown here (made by another cluster) to a free number.</summary>
    internal bool NeedsRemoteConfig(int vmId, string archive)
    {
        lock (_Lock)
        {
            var source = int.TryParse(archive.Split('/').ElementAtOrDefault(2), CultureInfo.InvariantCulture, out var id) ? id : 0;
            // Under another number (Relocate, number taken at the destination): the local VM bearing the backup's number is not the one backed up.
            return IsPbsArchive(archive) && _Guests.All(g => g.VmId != vmId) && (vmId != source || _Guests.All(g => g.VmId != source))
                   && _Backups.All(b => b.VolId != archive);
        }
    }

    /// <summary>Line of proxmox-backup-client when the storage has a key and the backup is unencrypted.</summary>
    internal const string KeyRefusalLine = "manifest has no signature, but an encryption key is set - refusing to trust a potentially tampered, unsigned backup";

    /// <summary>Next restore to a new number that fails leaving the VM half done ("state is NOT cleaned up"): tests.</summary>
    private bool _FailNextRestoreHalfway;

    /// <summary>With <see cref="_FailNextRestoreHalfway" />: another machine takes the number at once, itself locked "create".</summary>
    private bool _TakeNumberAfterFailure;

    /// <summary>Tests: the next restore to a new number fails mid-data, VM left locked "create".</summary>
    internal void FailNextRestoreHalfway(bool numberTaken = false)
    {
        lock (_Lock)
        {
            _FailNextRestoreHalfway = true;
            _TakeNumberAfterFailure = numberTaken;
        }
    }

    /// <summary>Tests: the machine of this number bears another name, without a task (number taken by another machine between two reads).</summary>
    internal void RenameGuestForTest(int vmId, string name)
    {
        lock (_Lock)
        {
            var guest = _Guests.First(g => g.VmId == vmId);
            guest.Config[guest.Type == "lxc" ? "hostname" : "name"] = name;
        }
    }

    /// <summary>Tests: a VM or a container bears this number.</summary>
    internal bool GuestExists(int vmId)
    {
        lock (_Lock)
            return _Guests.Any(g => g.VmId == vmId);
    }

    /// <summary>Volume of the original "pbs" storage when it has a key (<see cref="FakePveOptions.PbsEncryptionKey" />): its backups are unencrypted. Under lock.</summary>
    private bool KeyRefusesArchive(string archive) =>
        Options.PbsEncryptionKey is not null && IsPbsArchive(archive) && _Storages.First(s => s.Id == archive[..archive.IndexOf(':', StringComparison.Ordinal)]).Config is null;

    private bool IsPbsArchive(string archive)
    {
        var colon = archive.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && archive[(colon + 1)..].StartsWith("backup/", StringComparison.Ordinal)
                         && _Storages.Any(s => s.Id == archive[..colon] && s.Type == "pbs");
    }

    /// <summary>
    ///     Restore to a free number: the VM is born locked ("create") on <paramref name="node" />, with the configuration of the
    ///     backed-up machine if it still exists, otherwise a simple configuration. Like Proxmox: "unique" gives new MACs (otherwise
    ///     those of the backup), the pool is only the requested one ("pool"), and the other settings of the form (onboot, tags,
    ///     description…) replace those of the backup. Under lock.
    /// </summary>
    private FakeGuest RestoredGuest(string node, string type, int vmId, string archive, string? name,
        IReadOnlyDictionary<string, string>? remoteConfig = null, bool keepMacs = false, string? storage = null,
        IReadOnlyDictionary<string, string>? form = null)
    {
        var unique = form is not null && form.TryGetValue("unique", out var flag) && flag is "1" or "true";
        var source = _Backups.FirstOrDefault(b => b.VolId == archive)?.VmId
                     ?? (int.TryParse(archive.Split('/').ElementAtOrDefault(2), CultureInfo.InvariantCulture, out var id) ? id : 0);
        var guest = new FakeGuest { VmId = vmId, Type = type, Node = node, Status = "stopped", Lock = "create" };
        if (remoteConfig is not null && _Guests.All(g => g.VmId != source))
        {
            // Backup made by another cluster (shared PBS): its configuration, disks on the chosen storage, MACs kept without "unique".
            foreach (var (key, value) in remoteConfig.Where(c => c.Key is not ("digest" or "lock")))
            {
                var spec = value.Split(',')[0];
                var colon = spec.IndexOf(':', StringComparison.Ordinal);
                guest.Config[key] = storage is not null && colon > 0 && (Disk(key) || value.Contains("cloudinit", StringComparison.Ordinal))
                                    && !spec.Contains(":iso/", StringComparison.Ordinal)
                    ? storage + value[colon..]
                    : !keepMacs && NetKeyRegex().IsMatch(key) ? WithMac(value, vmId, key) : value;
            }
        }
        else if (_Guests.FirstOrDefault(g => g.VmId == source) is { } original)
        {
            foreach (var (key, value) in original.Config.Where(c => c.Key != "digest"))
            {
                guest.Config[key] = NetKeyRegex().IsMatch(key) ? WithMac(unique ? WithoutMac(type, value) : value, vmId, key)
                    : value.Replace($"-{source}-", $"-{vmId}-", StringComparison.Ordinal);
            }
        }
        else
        {
            guest.Config[type == "lxc" ? "hostname" : "name"] = $"restore-{source}";
            guest.Config["memory"] = "2048";
            guest.Config["cores"] = "2";
        }

        // Name given to the restore (name / hostname), like Proxmox which applies it over the backed-up configuration.
        if (name is { Length: > 0 })
            guest.Config[type == "lxc" ? "hostname" : "name"] = name;
        foreach (var (key, value) in (form ?? new Dictionary<string, string>()).Where(f => f.Key is "onboot" or "tags" or "description"))
            guest.Config[key] = value;
        // Network card given in the form (link_down of a copy): it replaces that of the backup, MAC generated if absent.
        foreach (var (key, value) in (form ?? new Dictionary<string, string>()).Where(f => NetKeyRegex().IsMatch(f.Key)))
            guest.Config[key] = WithMac(value, vmId, key);
        // Container: "unprivileged" from the form replaces the mode of the backup (pct restore --unprivileged); 0: the key disappears.
        if (type == "lxc" && form is not null && form.TryGetValue("unprivileged", out var unprivileged))
        {
            if (unprivileged is "1" or "true")
                guest.Config["unprivileged"] = "1";
            else
                guest.Config.Remove("unprivileged");
        }

        guest.Pool = form?.GetValueOrDefault("pool");
        _Guests.Add(guest);
        return guest;
    }

    /// <summary>
    ///     Network card without its MAC address, to generate a new one: "virtio=BC:24:…,bridge=vmbr0" → "virtio,bridge=vmbr0" (VM),
    ///     "hwaddr=…" removed (container).
    /// </summary>
    private static string WithoutMac(string type, string value)
    {
        var parts = value.Split(',').ToList();
        if (type == "lxc")
            return string.Join(',', parts.Where(p => !p.StartsWith("hwaddr=", StringComparison.Ordinal)));
        var equals = parts[0].IndexOf('=', StringComparison.Ordinal);
        if (equals > 0)
            parts[0] = parts[0][..equals];
        return string.Join(',', parts);
    }

    /// <summary>
    ///     Restore by overwriting: the configuration kept from the backup replaces that of the VM (disks on <paramref name="storage" />
    ///     if given); backup without a kept configuration (seeded by the demo): nothing changes. Under lock.
    /// </summary>
    private void RestoreBackupConfig(FakeGuest guest, string archive, string? storage)
    {
        if (!_BackupConfigs.TryGetValue(archive, out var text))
            return;
        var saved = text.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split(": ", 2)).Where(p => p.Length == 2).ToList();
        guest.Config.Clear();
        foreach (var pair in saved)
        {
            var (key, value) = (pair[0], pair[1]);
            var spec = value.Split(',')[0];
            var colon = spec.IndexOf(':', StringComparison.Ordinal);
            guest.Config[key] = storage is not null && colon > 0 && Disk(key) && !spec.Contains(":iso/", StringComparison.Ordinal) ? storage + value[colon..] : value;
        }
    }

    /// <summary>Removes a content ("rootdir"…) from a storage: a container no longer has its place there (test of a restore with no usable storage).</summary>
    internal void RemoveStorageContent(string storage, string content)
    {
        lock (_Lock)
        {
            var found = _Storages.First(s => s.Id == storage);
            found.Content = string.Join(',', found.Content.Split(',').Where(c => c != content));
        }
    }

    /// <summary>Tests: the backup carries this configuration (backup of another machine with the same number).</summary>
    internal void SetBackupConfig(string volId, string config)
    {
        lock (_Lock)
            _BackupConfigs[volId] = config;
    }

    /// <summary>Tests: forms received by POST /nodes/{node}/vzdump, in order.</summary>
    internal ConcurrentQueue<IReadOnlyDictionary<string, string>> VzdumpForms { get; } = new();

    /// <summary>Tests: the backup is no longer there (pruned in the meantime).</summary>
    internal void ForgetBackup(string volId)
    {
        lock (_Lock)
            _Backups.RemoveAll(b => b.VolId == volId);
    }

    /// <summary>Keeps the configuration of a backup that has just been made (under lock).</summary>
    private void KeepBackupConfig(string volId, FakeGuest guest, bool vma) => _BackupConfigs[volId] = ConfigText(guest, vma);
}
