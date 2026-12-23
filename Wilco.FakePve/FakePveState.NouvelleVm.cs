using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "New VM…": ISO images of the "local" storage (GET …/content?content=iso) and creation of an empty VM (POST /nodes/{node}/qemu
///     without an archive), in the real format: new disk allocated on the storage ("ceph-vm:50" → "ceph-vm:vm-N-disk-0,size=50G"), ISO as CD,
///     MAC address generated for each network card, qmcreate task (VM locked "create" until it ends).
/// </summary>
public sealed partial class FakePveState
{
    private readonly List<FakeIso> _Isos = [];

    /// <summary>
    ///     Demo ISOs on "local": two Debian, one Ubuntu, one Windows Server, the virtio drivers and a pfSense (filed under "Others" of
    ///     New VM).
    /// </summary>
    private void SeedIsos(DateTimeOffset now)
    {
        (string File, long Size, int DaysAgo)[] isos =
        [
            ("virtio-win-0.1.262.iso", 693L << 20, 5), ("debian-13.0.0-amd64-netinst.iso", 754L << 20, 12),
            ("ubuntu-24.04.1-live-server-amd64.iso", 2664L << 20, 40), ("fr-fr_windows_server_2022.iso", 5222L << 20, 90),
            ("debian-12.7.0-amd64-netinst.iso", 631L << 20, 200), ("pfSense-CE-2.8.0-RELEASE-amd64.iso", 780L << 20, 70)
        ];
        foreach (var (file, size, days) in isos)
            _Isos.Add(new FakeIso($"local:iso/{file}", "local", size, now.AddDays(-days).ToUnixTimeSeconds()));
    }

    /// <summary>ISOs of a storage, like GET …/content: volid, "iso" format, size, date added.</summary>
    private IEnumerable<Dictionary<string, object?>> IsoContent(FakeStorage storage) =>
        _Isos.Where(i => i.Storage == storage.Id && i.Content == "iso").Select(i => new Dictionary<string, object?>
        {
            ["volid"] = i.VolId, ["content"] = "iso", ["format"] = "iso", ["size"] = i.Size, ["ctime"] = i.CTime
        });

    /// <summary>Imported images of a storage ("import" content): volid, "qcow2" format, size, date added.</summary>
    private IEnumerable<Dictionary<string, object?>> ImportContent(FakeStorage storage) =>
        _Isos.Where(i => i.Storage == storage.Id && i.Content == "import").Select(i => new Dictionary<string, object?>
        {
            ["volid"] = i.VolId, ["content"] = "import", ["format"] = "qcow2", ["size"] = i.Size, ["ctime"] = i.CTime
        });

    /// <summary>
    ///     POST …/qemu/{vmid}/template: stopped VM converted to a template (qmtemplate task), its disks renamed "base-N-disk-M" like
    ///     Proxmox.
    /// </summary>
    internal string ConvertToTemplate(FakeGuest guest)
    {
        lock (_Lock)
        {
            if (guest.Template)
                throw new FakePveException(500, "you can't convert a template to a template");
            EnsureNotLocked(guest);
            if (guest.Snapshots.Count > 0)
                throw new FakePveException(500, "unable to create template, because VM contains snapshots");
            if (guest.Status == "running")
                throw new FakePveException(500, "you can't convert a VM to template if VM is running");
            return NewTask(guest.Node, "qmtemplate", guest.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                guest.Template = true;
                guest.Config["template"] = "1";
                foreach (var key in guest.Config.Keys.Where(k => DriveKeyRegex().IsMatch(k)).ToList())
                    guest.Config[key] = guest.Config[key].Replace($"vm-{guest.VmId}-disk-", $"base-{guest.VmId}-disk-", StringComparison.Ordinal);
            }, $"converting VM {guest.VmId} to template");
        }
    }

    /// <summary>
    ///     PUT …/qemu/{n°}/sendkey: like Proxmox, one key ("ret") to a running VM, without a task; refused if it is stopped or without
    ///     a key. Nothing is simulated on the guest side.
    /// </summary>
    internal void SendKey(FakeGuest guest, string? key)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (string.IsNullOrWhiteSpace(key))
            throw FakePveException.Param("key", "property is missing and it is not optional");
        lock (_Lock)
        {
            if (guest.Status != "running")
                throw new FakePveException(500, $"VM {guest.VmId} not running");
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/qemu without an archive: empty VM. Like Proxmox: 500 if the VMID is taken; a "storage:size" disk requires a
    ///     storage present on the node that accepts VM disks, then is allocated there; a CD "volid,media=cdrom" requires an existing ISO
    ///     of a storage of the node that accepts ISOs. The other keys are kept as is.
    /// </summary>
    internal string CreateVm(string node, int vmId, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (_Guests.FirstOrDefault(g => g.VmId == vmId) is { } existing)
                throw new FakePveException(500, $"unable to create VM {vmId} - VM {vmId} already exists on node '{existing.Node}'");

            var guest = new FakeGuest { VmId = vmId, Type = "qemu", Node = node, Status = "stopped", Lock = "create", Created = DateTimeOffset.UtcNow };
            var allocated = new List<(FakeStorage Storage, long Size)>();
            foreach (var (key, value) in form.Where(kv => kv.Key is not ("vmid" or "start" or "pool")).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                guest.Config[key] = DriveKeyRegex().IsMatch(key) ? Drive(node, vmId, value, allocated)
                    : NetKeyRegex().IsMatch(key) ? WithMac(value, vmId, key)
                    : value;
            }

            foreach (var (storage, size) in allocated)
                storage.Used += size;
            // Pool requested at creation: it must exist, as in Proxmox.
            if (form.GetValueOrDefault("pool") is { Length: > 0 } poolId)
                guest.Pool = FindPool(poolId).Id;
            // New VM: system taken from its installation ISO (VirtIO drivers excluded) or from the imported image; silent agent as long as the ISO
            // is in the drive.
            guest.Fresh = true;
            guest.InstallIso = guest.Config.Values.Where(v => v.Contains("media=cdrom", StringComparison.Ordinal)).Select(v => v.Split(',')[0])
                .FirstOrDefault(v => v.Contains(":iso/", StringComparison.Ordinal) && !v.Contains("virtio-win", StringComparison.OrdinalIgnoreCase));
            var image = form.Values.SelectMany(v => v.Split(',')).FirstOrDefault(p => p.StartsWith("import-from=", StringComparison.Ordinal));
            guest.LinuxSystem = FakeSoftware.LinuxOsFrom(guest.InstallIso ?? image);
            _Guests.Add(guest);
            var start = form.GetValueOrDefault("start") is "1" or "true";
            return NewTask(node, "qmcreate", vmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                guest.Lock = null;
                if (start)
                    Start(guest);
            }, $"create VM {vmId}: {string.Join(", ", allocated.Select(a => $"{a.Storage.Id} {a.Size >> 30}G"))}");
        }
    }

    /// <summary>
    ///     Line of a drive: CD checked, cloud-init drive ("storage:cloudinit"), new disk allocated ("storage:size") or imported
    ///     from an image ("storage:0,import-from=volume", size of the image), existing volume kept.
    /// </summary>
    private string Drive(string node, int vmId, string value, List<(FakeStorage Storage, long Size)> allocated)
    {
        var parts = value.Split(',');
        var spec = parts[0];
        if (value.Contains("media=cdrom", StringComparison.Ordinal))
            return Cdrom(node, value);
        if (spec.EndsWith(":cloudinit", StringComparison.Ordinal))
            return $"{spec[..spec.IndexOf(':', StringComparison.Ordinal)]}:vm-{vmId}-cloudinit,media=cdrom";
        if (parts.FirstOrDefault(p => p.StartsWith("import-from=", StringComparison.Ordinal)) is { } import)
        {
            var source = import["import-from=".Length..];
            var image = _Isos.FirstOrDefault(i => i.VolId == source && i.Content == "import" && _Storages.Any(s => s.Id == i.Storage && s.IsOn(node)))
                        ?? throw new FakePveException(500, $"volume '{source}' does not exist");
            var target = spec.Split(':')[0];
            var importedGb = (int)Math.Ceiling(image.Size / (double)(1L << 30));
            parts = [$"{target}:{importedGb}", .. parts.Skip(1).Where(p => p != import)];
            value = string.Join(',', parts);
            spec = parts[0];
        }

        var colon = spec.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !int.TryParse(spec[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var gigabytes))
            return value;
        var id = spec[..colon];
        var storage = _Storages.FirstOrDefault(s => s.Id == id) ?? throw new FakePveException(500, $"storage '{id}' does not exist");
        if (!storage.IsOn(node))
            throw new FakePveException(500, $"storage '{id}' is not available on node '{node}'");
        if (!storage.Accepts("images"))
            throw new FakePveException(500, $"storage '{id}' does not support vm images");
        var size = (long)gigabytes << 30;
        if (storage.Total - storage.Used - allocated.Where(a => a.Storage == storage).Sum(a => a.Size) < size)
            throw new FakePveException(500, $"unable to create image: not enough space on storage '{id}'");
        var disk = allocated.Count;
        allocated.Add((storage, size));
        var options = string.Join("", parts.Skip(1).Select(p => "," + p));
        return string.Create(CultureInfo.InvariantCulture, $"{id}:vm-{vmId}-disk-{disk}{options},size={gigabytes}G");
    }

    /// <summary>CD drive "volid,media=cdrom": empty or physical drive kept as is, otherwise an ISO seen by the node (size added).</summary>
    private string Cdrom(string node, string value)
    {
        var spec = value.Split(',')[0];
        if (spec == "none" || spec == "cdrom")
            return value;
        var iso = _Isos.FirstOrDefault(i => i.VolId == spec && _Storages.Any(s => s.Id == i.Storage && s.IsOn(node) && s.Accepts("iso")))
                  ?? throw new FakePveException(500, $"volume '{spec}' does not exist");
        return value.Contains(",size=", StringComparison.Ordinal) ? value : $"{value},size={iso.Size >> 20}M";
    }

    /// <summary>
    ///     POST …/storage/{storage}/upload (multipart: content=iso, file "filename") and …/download-url: like Proxmox, the storage must
    ///     be on the node and accept ISOs, an existing file is not overwritten; the ISO appears at the end of the task (imgcopy, download).
    /// </summary>
    internal string AddIso(string node, string storage, string? content, string? fileName, long size, bool download)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node)) ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            // Like Proxmox: uploading or downloading an ISO or an image requires Datastore.AllocateTemplate on the storage.
            EnsureAllowed($"/storage/{storage}", "Datastore.AllocateTemplate");
            if (content is not ("iso" or "import") || !s.Accepts(content))
                throw new FakePveException(500, $"storage '{storage}' does not support content-type '{content}'");
            if (string.IsNullOrWhiteSpace(fileName))
                throw new FakePveException(400, "filename: property is missing and it is not optional");
            var volId = $"{storage}:{content}/{fileName}";
            if (_Isos.Any(i => i.VolId == volId))
                throw new FakePveException(500, $"refusing to override existing file '{fileName}'");
            // Imported cloud image: about 3 GB once in qcow2.
            var stored = content == "import" ? 3L << 30 : size;
            return NewTask(node, download ? "download" : "imgcopy", "",
                () => _Isos.Add(new FakeIso(volId, storage, stored, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), content)),
                download ? $"downloading {fileName} to {storage}" : $"starting file import from: {fileName}");
        }
    }

    /// <summary>
    ///     DELETE …/storage/{storage}/content/{volume}: an ISO of the storage, or a backup (vzdump) of a non-PBS storage, deleted by
    ///     a task (imgdel); a protected backup is refused, like Proxmox.
    /// </summary>
    internal string DeleteIso(string node, string storage, string volume)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (_Backups.FirstOrDefault(b => b.VolId == volume && b.Storage == storage && _Storages.Any(s => s.Id == storage && s.IsOn(node))) is { } backup)
            {
                if (backup.Protected)
                    throw new FakePveException(500, $"cannot delete protected backup '{volume}'");
                _Backups.Remove(backup);
                var used = _Storages.First(s => s.Id == storage);
                used.Used = Math.Max(0, used.Used - backup.Size);
                return NewTask(node, "imgdel", "", () => { }, $"removed volume '{volume}'");
            }

            // Like Proxmox: deleting a volume (other than a backup) requires Datastore.Allocate on the storage.
            EnsureAllowed($"/storage/{storage}", "Datastore.Allocate");
            var iso = _Isos.FirstOrDefault(i => i.VolId == volume && i.Storage == storage && _Storages.Any(s => s.Id == storage && s.IsOn(node)))
                      ?? throw new FakePveException(500, $"volume '{volume}' does not exist");
            _Isos.Remove(iso);
            return NewTask(node, "imgdel", "", () => { }, $"removed volume '{volume}'");
        }
    }

    /// <summary>Network card without a MAC address ("virtio,bridge=vnet20"): Proxmox generates one ("virtio=BC:24:11:…,bridge=vnet20").</summary>
    private string WithMac(string value, int vmId, string key)
    {
        var parts = value.Split(',');
        if (parts[0].Contains('=', StringComparison.Ordinal))
            return value;
        var index = int.Parse(key[3..], CultureInfo.InvariantCulture);
        parts[0] = string.Create(CultureInfo.InvariantCulture, $"{parts[0]}=BC:24:11:{Options.Seed:X2}:{vmId % 256:X2}:{(vmId / 256 + index) % 256:X2}");
        return string.Join(',', parts);
    }

    [GeneratedRegex("^(scsi|sata|ide|virtio)[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex DriveKeyRegex();

    [GeneratedRegex("^net[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex NetKeyRegex();
}

/// <summary>ISO image (or imported cloud image, "import" content) of a storage.</summary>
/// <summary>ISO, image or container template of a storage; Node: node that carries it on a local storage (downloaded there), null: each one.</summary>
internal sealed record FakeIso(string VolId, string Storage, long Size, long CTime, string Content = "iso", string? Node = null)
{
    public bool IsOn(string node) => Node is null || Node == node;
}
