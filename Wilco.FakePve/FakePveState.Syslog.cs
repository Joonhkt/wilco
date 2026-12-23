using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Log of a node (GET /nodes/{node}/syslog, Logs) in the real format: <c>[{ "n": 1, "t": "Nov 01 14:32:08 nœud proc[pid]: …" }]</c>,
///     oldest first (journalctl -o short), bounded by <c>since</c>, <c>until</c>, <c>start</c> and <c>limit</c> (50 by default). With <c>service=pvedaemon</c> (Health › inactive accounts):
///     the lines of <see cref="Syslog(string, string?)" />, the only GET route of this path.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly (int Minutes, string Text)[] _Syslog =
    [
        (1, "pvedaemon[1423]: authentication failure; rhost=172.22.0.14 user=admin@pam msg=Authentication failure"),
        (13, "pvestatd[1190]: storage 'backup-nas' is not online"),
        (14, "pvestatd[1190]: storage 'backup-nas' is not online"),
        (15, "pvestatd[1190]: storage 'backup-nas' is not online"),
        (35, "pvestatd[1190]: unable to activate storage 'backup-nas' - directory '/mnt/pve/backup-nas' does not exist or is unreachable"),
        (62, "pveproxy[2210]: worker 2214 finished"),
        (95, "systemd[1]: Started Daily apt download activities."),
        (180, "kernel: EXT4-fs warning (device sda2): ext4_dx_add_entry: Directory index full!"),
        (330, "pvedaemon[1423]: authentication failure; rhost=172.22.0.22 user=root@pam msg=Authentication failure"),
        (600, "corosync[1102]:   [KNET  ] link: host: 2 link: 0 is down"),
        (900, "systemd[1]: Finished Proxmox VE replication runner.")
    ];

    /// <summary>Requested lines and total number of lines of the period (Proxmox "total" attribute).</summary>
    public (IReadOnlyList<Dictionary<string, object>> Rows, int Total) Syslog(string node, string? since, string? until, int? start, int? limit)
    {
        lock (_Lock)
            EnsureNode(node);
        var now = DateTime.Now;
        DateTime? from = DateTime.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.None, out var s) ? s : null;
        DateTime? to = DateTime.TryParse(until, CultureInfo.InvariantCulture, DateTimeStyles.None, out var u) ? u : null;
        // FAKEPVE_SYSLOG_LINES (load measurement): that many extra lines, spread over 24 h, to weigh on the Logs analysis.
        var extra = int.TryParse(Environment.GetEnvironmentVariable("FAKEPVE_SYSLOG_LINES"), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
        var lines = _Syslog
            .Concat(Enumerable.Range(0, Math.Clamp(extra, 0, 200_000)).Select(i => (Minutes: i * 1440 / Math.Max(1, extra), Text:
                $"pveproxy[{2200 + i % 50}]: worker {i} finished; rhost=172.22.{i % 250}.{i % 200} user=u{i % 40}@pve request {i} took {i % 900} ms")))
            .Select(l => (At: now.AddMinutes(-l.Minutes - (node.Length % 3)), l.Text))
            .Where(l => (from is null || l.At >= from) && (to is null || l.At <= to))
            .OrderBy(l => l.At)
            .Select(l => $"{l.At.ToString("MMM dd HH:mm:ss", CultureInfo.InvariantCulture)} {node} {l.Text}")
            .ToList();
        if (lines.Count == 0)
            lines.Add("-- No entries --");
        return ([.. lines.Skip(Math.Max(0, start ?? 0)).Take(Math.Max(1, limit ?? 50)).Select((t, i) => new Dictionary<string, object> { ["n"] = (start ?? 0) + i + 1, ["t"] = t })],
            lines.Count);
    }
}
