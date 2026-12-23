using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "dirs &lt;chemin&gt;" of the SSH key, in the format of the real script: "exists=0|1", "here=fs|libre|disque" (the folder,
///     or its closest existing parent), then "dir=fs|libre|disque|nom" per subfolder. Simulated tree of a Proxmox node:
///     system on NVMe (free space decreasing from one node to the next, the third has little), kernel /proc and /sys, /mnt/pve/&lt;stockage&gt;
///     over NFS for each network storage, and the folder of each dir storage created (POST /storage) on its nodes.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly string[] _FakeDirs =
    [
        "/boot", "/etc", "/home", "/mnt", "/mnt/pve", "/opt", "/proc", "/root", "/srv", "/sys", "/tmp", "/usr", "/var", "/var/backups", "/var/cache",
        "/var/lib", "/var/lib/pve-cluster", "/var/lib/vz", "/var/lib/vz/dump", "/var/lib/vz/images", "/var/lib/vz/template", "/var/log", "/var/tmp"
    ];

    /// <summary>"dirs": path checked as the script does (code 2 otherwise), read without modifying anything.</summary>
    internal (int Exit, List<string> Output) Dirs(string node, string path)
    {
        if (path.Length > 200 || !FakeDirsPathRegex().IsMatch(path) || path.Split('/').Any(p => p is "." or ".."))
            return (2, [$"commande refusée : dirs {path}"]);
        lock (_Lock)
        {
            var tree = DirTree(node);
            var at = path;
            while (!tree.ContainsKey(at))
                at = FakeParent(at);
            string Facts(string dir)
            {
                var (fs, free, disk) = tree[dir];
                return string.Create(CultureInfo.InvariantCulture, $"{fs}|{free}|{disk}");
            }

            var output = new List<string> { at == path ? "exists=1" : "exists=0", $"here={Facts(at)}" };
            if (at == path)
            {
                output.AddRange(tree.Keys.Where(k => k != "/" && FakeParent(k) == path).Order(StringComparer.Ordinal).Take(100)
                    .Select(k => $"dir={Facts(k)}|{k[(k.LastIndexOf('/') + 1)..]}"));
            }

            return (0, output);
        }
    }

    /// <summary>Folders of the node and their "filesystem, free space, disk"; a folder inherits those of its parent.</summary>
    private Dictionary<string, (string Fs, long Free, string Disk)> DirTree(string node)
    {
        var rank = Math.Max(0, _Nodes.FindIndex(n => n.Name == node));
        long free = rank switch { 0 => 412L << 30, 1 => 388L << 30, 2 => 96L << 30, _ => 300L << 30 };
        var system = ("ext4", free, "nvme");
        var tree = new Dictionary<string, (string, long, string)>(StringComparer.Ordinal) { ["/"] = system };
        foreach (var dir in _FakeDirs)
            tree[dir] = dir switch { "/proc" => ("proc", 0, ""), "/sys" => ("sysfs", 0, ""), _ => system };
        foreach (var storage in _Storages.Where(s => s.Type is "nfs" or "cifs" && s.IsOn(node)))
            tree[$"/mnt/pve/{storage.Id}"] = (storage.Type == "cifs" ? "cifs" : "nfs4", storage.Total - storage.Used, "");
        foreach (var storage in _Storages.Where(s => s.Type == "dir" && s.IsOn(node) && s.Config?.GetValueOrDefault("path") is string))
        {
            // Folder created by Proxmox when the storage is activated (create-base-path), with its parents.
            for (var dir = (string)storage.Config!["path"]!; dir != "/" && !tree.ContainsKey(dir); dir = FakeParent(dir))
                tree[dir] = system;
        }

        return tree;
    }

    private static string FakeParent(string path)
    {
        var slash = path.TrimEnd('/').LastIndexOf('/');
        return slash <= 0 ? "/" : path[..slash];
    }

    [GeneratedRegex(@"^/([A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FakeDirsPathRegex();
}
