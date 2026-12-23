using System.Globalization;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Cloud-init: GET …/cloudinit (image values and pending ones, in the Proxmox format), PUT …/cloudinit (image regenerated),
///     GET …/cloudinit/dump (user-data, network-config, meta-data derived from the configuration).
/// </summary>
public sealed partial class FakePveState
{
    private static readonly string[] _CloudInitKeys = ["ciuser", "cipassword", "sshkeys", "nameserver", "searchdomain", "ciupgrade"];

    /// <summary>Cloud-init settings of the configuration (ci…, ipconfigN, nameserver, searchdomain, sshkeys).</summary>
    private static Dictionary<string, string> CloudInitSettings(FakeGuest g) =>
        g.Config.Where(c => IsCloudInitKey(c.Key)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);

    private static bool IsCloudInitKey(string key) => _CloudInitKeys.Contains(key) || key.StartsWith("ipconfig", StringComparison.Ordinal);

    private static bool HasCloudInitDrive(FakeGuest g) => g.Config.Values.Any(v => v.Contains("cloudinit", StringComparison.Ordinal));

    /// <summary>GET …/cloudinit: [{ key, value, pending, delete }] like Proxmox (image value, pending value).</summary>
    internal List<Dictionary<string, object?>> CloudInitValues(FakeGuest g)
    {
        lock (_Lock)
        {
            var current = CloudInitSettings(g);
            var image = g.CloudInitImage ?? current;
            var list = new List<Dictionary<string, object?>>();
            foreach (var key in current.Keys.Union(image.Keys).Order(StringComparer.Ordinal))
            {
                var item = new Dictionary<string, object?> { ["key"] = key };
                var inImage = image.TryGetValue(key, out var before);
                var inConfig = current.TryGetValue(key, out var after);
                if (inImage)
                    item["value"] = before;
                if (inConfig && (!inImage || before != after))
                    item["pending"] = after;
                if (inImage && !inConfig)
                    item["delete"] = 1;
                list.Add(item);
            }

            return list;
        }
    }

    /// <summary>PUT …/cloudinit: the image takes the settings of the configuration again; without a cloud-init drive, 500 error like Proxmox.</summary>
    internal void RegenerateCloudInit(FakeGuest g)
    {
        lock (_Lock)
        {
            if (!HasCloudInitDrive(g))
                throw new FakePveException(500, "no cloudinit disk found");
            // Snippet referenced by "cicustom" missing from the node (QEMU agent of new VMs), like Proxmox.
            if (MissingSnippet(g) is { } missing)
                throw new FakePveException(500, missing);
            g.CloudInitImage = null;
        }
    }

    /// <summary>GET …/cloudinit/dump?type=user|network|meta: generated file, like Proxmox (YAML text).</summary>
    internal string CloudInitDump(FakeGuest g, string type)
    {
        lock (_Lock)
        {
            var text = new StringBuilder();
            switch (type)
            {
                case "user":
                    text.Append("#cloud-config\n").Append("hostname: ").Append(g.Name).Append("\nmanage_etc_hosts: true\n");
                    if (g.Config.GetValueOrDefault("ciuser") is { } user)
                        text.Append("user: ").Append(user).Append('\n');
                    if (g.Config.GetValueOrDefault("cipassword") is { Length: > 0 } password)
                        text.Append("password: ").Append(password).Append('\n'); // like Proxmox: hash (Linux) or clear text (Windows), masked by the API
                    var keys = Uri.UnescapeDataString(g.Config.GetValueOrDefault("sshkeys") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (keys.Length > 0)
                        text.Append("ssh_authorized_keys:\n").AppendJoin("", keys.Select(k => $"  - {k.Trim()}\n"));
                    text.Append("package_upgrade: ").Append(g.Config.GetValueOrDefault("ciupgrade") == "0" ? "false" : "true").Append('\n');
                    break;
                case "network":
                    text.Append("version: 1\nconfig:\n");
                    foreach (var (key, value) in g.Config.Where(c => c.Key.StartsWith("ipconfig", StringComparison.Ordinal)).OrderBy(c => c.Key, StringComparer.Ordinal))
                    {
                        text.Append(CultureInfo.InvariantCulture, $"  - type: physical\n    name: eth{key[8..]}\n    subnets:\n");
                        var parts = value.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
                        if (parts.GetValueOrDefault("ip") is "dhcp" or null)
                            text.Append("      - type: dhcp4\n");
                        else
                        {
                            text.Append("      - type: static\n        address: '").Append(parts["ip"]).Append("'\n");
                            if (parts.GetValueOrDefault("gw") is { } gw)
                                text.Append("        gateway: '").Append(gw).Append("'\n");
                        }
                    }

                    if (g.Config.GetValueOrDefault("nameserver") is { } dns)
                        text.Append("  - type: nameserver\n    address:\n").AppendJoin("", dns.Split(' ').Select(d => $"      - '{d}'\n"));
                    break;
                default:
                    text.Append("instance-id: ").Append(Convert.ToHexString(Encoding.UTF8.GetBytes($"{g.VmId}-{g.Name}"))[..16].ToLowerInvariant()).Append('\n');
                    break;
            }

            return text.ToString();
        }
    }
}
