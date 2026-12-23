using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Backup of a host's configuration (maintenance SSH key): "host-backup" answers like
///     proxmox-backup-client (pve-cluster, etc, root archives, then the pruning, group host/&lt;datacenter&gt;-&lt;nœud&gt;) without modifying anything on
///     the node; "host-restore" puts the copy in /root/restauration-jj-mm-hhmm, refused if the folder is already there. The group id always
///     ends with the node name, as the script checks. The fake PVE does not reach the fake PBS: the copies wilco reads
///     are those seeded by the fake PBS (<see cref="FakePveOptions.PbsHostBackups" />). Arguments checked as the script does.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly string[] _HostRestoreParts = ["network", "ssh", "etc", "cluster", "root", "cron"];

    /// <summary>Copies put by "host-restore": "node|folder".</summary>
    private readonly HashSet<string> _HostRestored = new(StringComparer.Ordinal);

    /// <summary>Folders put on a node by "host-restore" (tests).</summary>
    public IReadOnlyList<string> HostRestoredFolders(string node)
    {
        lock (_Lock)
            return [.. _HostRestored.Where(k => k.StartsWith(node + "|", StringComparison.Ordinal)).Select(k => k[(node.Length + 1)..]).Order(StringComparer.Ordinal)];
    }

    /// <summary>Tests: the pruning of old copies (proxmox-backup-client prune) fails, the copy itself is made.</summary>
    internal bool HostBackupPruneFails { get; set; }

    internal (int Exit, List<string> Output) HostBackup(string node, string argument)
    {
        if (HostBackupArgRegex().Match(argument) is not { Success: true } match || !match.Groups[2].Value.EndsWith("-" + node, StringComparison.Ordinal))
            return (2, [$"commande refusée : host-backup {argument}"]);
        var id = match.Groups[2].Value;
        var repository = match.Groups[4].Value;
        var now = DateTimeOffset.UtcNow;
        var stamp = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return (0,
        [
            $"Starting backup: host/{id}/{stamp}",
            $"Client name: {node}",
            "Starting backup protocol: " + now.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture),
            "No previous manifest available.",
            $"Upload directory '/var/lib/pve-cluster' to '{repository}' as pve-cluster.pxar.didx",
            "pve-cluster.pxar: had to backup 1.48 MiB of 1.48 MiB (compressed 212.40 KiB) in 0.09 s (average 16.44 MiB/s)",
            $"Upload directory '/etc' to '{repository}' as etc.pxar.didx",
            "etc.pxar: had to backup 6.21 MiB of 6.21 MiB (compressed 1.38 MiB) in 0.31 s (average 20.03 MiB/s)",
            $"Upload directory '/root' to '{repository}' as root.pxar.didx",
            "root.pxar: had to backup 34.02 MiB of 34.02 MiB (compressed 21.77 MiB) in 1.12 s (average 30.37 MiB/s)",
            "Uploaded backup catalog (12.18 KiB)",
            "Duration: 1.64s",
            "End Time: " + now.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture),
            HostBackupPruneFails ? "prune=failed" : "prune=done",
            "host-backup=done"
        ]);
    }

    internal (int Exit, List<string> Output) HostRestore(string node, string argument)
    {
        if (HostRestoreArgRegex().Match(argument) is not { Success: true } match
            || match.Groups[2].Value.Split('+').Any(p => !_HostRestoreParts.Contains(p, StringComparer.Ordinal))
            || !match.Groups[4].Value.EndsWith("-" + node, StringComparison.Ordinal))
            return (2, [$"commande refusée : host-restore {argument}"]);
        var folder = "/root/restauration-" + match.Groups[3].Value;
        lock (_Lock)
        {
            if (!_HostRestored.Add($"{node}|{folder}"))
                return (3, [$"{folder} existe déjà sur {node} : rien n'est remplacé"]);
        }

        var when = DateTimeOffset.FromUnixTimeSeconds(long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return (0, [$"restore host/{match.Groups[4].Value}/{when} → {folder}", $"restored={folder}"]);
    }

    /// <summary>"copies,id,namespace,repository": like the script check.</summary>
    [GeneratedRegex(@"^([1-9][0-9]{0,2}),([A-Za-z0-9_][A-Za-z0-9._-]{0,99}),(_|[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+){0,6}),([A-Za-z0-9._-]+@[A-Za-z0-9._-]+(?:![A-Za-z0-9._-]+)?@[A-Za-z0-9.-]+:[0-9]{1,5}:[A-Za-z0-9_][A-Za-z0-9._-]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostBackupArgRegex();

    /// <summary>"time,parts,jj-mm-hhmm,id,namespace,repository": like the script check.</summary>
    [GeneratedRegex(@"^([1-9][0-9]{0,10}),([a-z]+(?:\+[a-z]+)*),([0-3][0-9]-[01][0-9]-[0-2][0-9][0-5][0-9]),([A-Za-z0-9_][A-Za-z0-9._-]{0,99}),(_|[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+){0,6}),([A-Za-z0-9._-]+@[A-Za-z0-9._-]+(?:![A-Za-z0-9._-]+)?@[A-Za-z0-9.-]+:[0-9]{1,5}:[A-Za-z0-9_][A-Za-z0-9._-]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostRestoreArgRegex();
}
