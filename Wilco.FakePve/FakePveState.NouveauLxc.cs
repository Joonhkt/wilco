using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "New LXC": container templates of the "local" storage (GET …/content?content=vztmpl), list of downloadable templates
///     (GET /nodes/{node}/aplinfo) and their download (POST, "download" task), creation of a container from a template (POST
///     /nodes/{node}/lxc without "restore"), in the real format: root disk and mount points allocated ("ceph-vm:8" →
///     "ceph-vm:vm-N-disk-0,size=8G"), MAC address generated, vzcreate task.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Templates offered by the Proxmox repository (aplinfo): Debian 12, Ubuntu 24.04, Alpine 3.20.</summary>
    private static readonly (string Template, string Os, string Headline, long Size)[] _Appliances =
    [
        ("debian-12-standard_12.7-1_amd64.tar.zst", "debian-12", "Debian 12 Bookworm (standard)", 126L << 20),
        ("ubuntu-24.04-standard_24.04-2_amd64.tar.zst", "ubuntu-24.04", "Ubuntu 24.04 Noble (standard)", 142L << 20),
        ("alpine-3.20-default_20240908_amd64.tar.xz", "alpine-3.20", "Alpine Linux 3.20 (default)", 3L << 20)
    ];

    /// <summary>The Debian 12 template already on "local" (the others get downloaded).</summary>
    private void SeedLxcTemplates(DateTimeOffset now) =>
        _Isos.Add(new FakeIso($"local:vztmpl/{_Appliances[0].Template}", "local", _Appliances[0].Size, now.AddDays(-30).ToUnixTimeSeconds(), "vztmpl"));

    /// <summary>Container templates of a storage as seen from a node (each one's "local" is its own), like GET …/content?content=vztmpl.</summary>
    private IEnumerable<Dictionary<string, object?>> TemplateContent(FakeStorage storage, string node) =>
        _Isos.Where(i => i.Storage == storage.Id && i.Content == "vztmpl" && i.IsOn(node)).Select(i => new Dictionary<string, object?>
        {
            ["volid"] = i.VolId, ["content"] = "vztmpl", ["format"] = i.VolId.EndsWith(".tar.xz", StringComparison.Ordinal) ? "txz" : "tzst",
            ["size"] = i.Size, ["ctime"] = i.CTime
        });

    /// <summary>GET /nodes/{node}/aplinfo: downloadable templates (type "lxc", section "system").</summary>
    internal List<Dictionary<string, object?>> Appliances(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return
            [
                .. _Appliances.Select(a => new Dictionary<string, object?>
                {
                    ["template"] = a.Template, ["os"] = a.Os, ["headline"] = a.Headline, ["section"] = "system", ["type"] = "lxc",
                    ["package"] = a.Os, ["version"] = "1", ["location"] = $"http://download.proxmox.com/images/system/{a.Template}"
                })
            ];
        }
    }

    /// <summary>POST /nodes/{node}/aplinfo (storage, template): the template arrives on the storage at the end of a "download" task.</summary>
    internal string DownloadAppliance(string node, string? storage, string? template)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node)) ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            if (!s.Accepts("vztmpl"))
                throw new FakePveException(500, $"storage '{storage}' does not support templates");
            var appliance = _Appliances.FirstOrDefault(a => a.Template == template);
            if (appliance.Template is null)
                throw new FakePveException(400, $"no such template '{template}'");
            var volId = $"{s.Id}:vztmpl/{appliance.Template}";
            if (_Isos.Any(i => i.VolId == volId && i.IsOn(node)))
                throw new FakePveException(500, $"template '{appliance.Template}' already exists");
            // Local storage: the template only arrives on this node.
            return NewTask(node, "download", "",
                () => _Isos.Add(new FakeIso(volId, s.Id, appliance.Size, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "vztmpl", s.Shared ? null : node)),
                $"downloading {appliance.Template} to {s.Id}");
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/lxc without "restore": container created from a template seen by the node. Like Proxmox: 500 if the VMID is taken or
    ///     the template absent; root disk and mount points "storage:size" allocated on a storage of the node that accepts containers.
    /// </summary>
    internal string CreateContainer(string node, int vmId, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (_Guests.FirstOrDefault(g => g.VmId == vmId) is { } existing)
                throw new FakePveException(500, $"unable to create CT {vmId} - CT {vmId} already exists on node '{existing.Node}'");
            var template = form.GetValueOrDefault("ostemplate") ?? throw new FakePveException(400, "ostemplate: property is missing and it is not optional");
            if (!_Isos.Any(i => i.VolId == template && i.Content == "vztmpl" && i.IsOn(node) && _Storages.Any(s => s.Id == i.Storage && s.IsOn(node))))
                throw new FakePveException(500, $"volume '{template}' does not exist");

            var guest = new FakeGuest { VmId = vmId, Type = "lxc", Node = node, Status = "stopped", Lock = "create" };
            var allocated = new List<(FakeStorage Storage, long Size)>();
            foreach (var (key, value) in form.Where(kv => kv.Key is not ("vmid" or "start" or "ostemplate" or "password" or "ssh-public-keys" or "pool"))
                         .OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                guest.Config[key] = key == "rootfs" || ContainerMountKey().IsMatch(key) ? ContainerVolume(node, vmId, value, allocated)
                    : NetKeyRegex().IsMatch(key) && !value.Contains("hwaddr=", StringComparison.Ordinal)
                        ? string.Create(CultureInfo.InvariantCulture, $"{value},hwaddr=BC:24:11:{Options.Seed:X2}:{vmId % 256:X2}:{vmId / 256 % 256:X2}")
                        : value;
            }

            guest.Config["ostype"] = template.Contains("alpine", StringComparison.Ordinal) ? "alpine" : template.Contains("ubuntu", StringComparison.Ordinal) ? "ubuntu" : "debian";
            foreach (var (storage, size) in allocated)
                storage.Used += size;
            if (form.GetValueOrDefault("pool") is { Length: > 0 } poolId)
                guest.Pool = FindPool(poolId).Id;
            _Guests.Add(guest);
            var start = form.GetValueOrDefault("start") is "1" or "true";
            return NewTask(node, "vzcreate", vmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                guest.Lock = null;
                if (start)
                    Start(guest);
            }, $"create CT {vmId} from {template}");
        }
    }

    /// <summary>"storage:size[,mp=/data]": new volume allocated on a storage of the node that accepts containers (rootdir).</summary>
    private string ContainerVolume(string node, int vmId, string value, List<(FakeStorage Storage, long Size)> allocated)
    {
        var parts = value.Split(',');
        var colon = parts[0].IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !double.TryParse(parts[0][(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var gigabytes))
            return value;
        var id = parts[0][..colon];
        var storage = _Storages.FirstOrDefault(s => s.Id == id) ?? throw new FakePveException(500, $"storage '{id}' does not exist");
        if (!storage.IsOn(node))
            throw new FakePveException(500, $"storage '{id}' is not available on node '{node}'");
        if (!storage.Accepts("rootdir"))
            throw new FakePveException(500, $"storage '{id}' does not support container directories");
        var size = (long)(gigabytes * (1L << 30));
        if (storage.Total - storage.Used - allocated.Where(a => a.Storage == storage).Sum(a => a.Size) < size)
            throw new FakePveException(500, $"unable to create image: not enough space on storage '{id}'");
        var disk = allocated.Count;
        allocated.Add((storage, size));
        var options = string.Join("", parts.Skip(1).Select(p => "," + p));
        return string.Create(CultureInfo.InvariantCulture, $"{id}:vm-{vmId}-disk-{disk}{options},size={gigabytes:0.#}G");
    }

    [GeneratedRegex("^mp[0-9]+$")]
    private static partial Regex ContainerMountKey();
}
