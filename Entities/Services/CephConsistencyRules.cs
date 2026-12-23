using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Ceph consistency check before any action (pure core): the monmap ("ceph mon dump") against /etc/pve/ceph.conf (sections
///     [mon.X], mon_host), the managers against the /var/lib/ceph/mgr folders, the monitors of the monmap against the running services,
///     the OSD folders against the OSDs of the cluster. Nothing is written here: the discrepancies and their suggested repair come out as data,
///     the API shows them in the action window and performs the armed repair. Example: "pveceph mon create" refused on pve-demo3
///     ("monitor address '192.0.2.13' already in use") because ceph.conf keeps [mon.pve-demo3] and 192.0.2.13 in mon_host although the
///     monitor is no longer in the monmap. Only IPv4 addresses are compared (an IPv6 address is never reported as leftover).
/// </summary>
public static partial class CephConsistencyRules
{
    private static readonly IReadOnlyList<CephGesture> _Every = [CephGesture.Setup, CephGesture.Osd, CephGesture.Unblock];
    private static readonly IReadOnlyList<CephGesture> _SetupOnly = [CephGesture.Setup];

    /// <summary>IPv4 addresses of a text: "[v2:192.0.2.11:3300/0,v1:192.0.2.11:6789/0]", "192.0.2.11", "v2:192.0.2.11:3300".</summary>
    public static IReadOnlyList<string> Hosts(string? text) =>
        text is null ? [] : [.. Ipv4().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal)];

    /// <summary>IP address of a monitor from its raw address in the monmap (the first one), null if it cannot be read.</summary>
    public static string? HostOf(string? address) => Hosts(address) is [var first, ..] ? first : null;

    /// <summary>[mon.X] sections of a ceph.conf: the names of the monitors.</summary>
    public static IReadOnlyList<string> ConfMonitors(string? conf) =>
        conf is null ? [] : [.. Lines(conf).Select(l => SectionName(l)).OfType<string>().Where(s => s.StartsWith("mon.", StringComparison.Ordinal)).Select(s => s[4..]).Distinct(StringComparer.Ordinal)];

    /// <summary>IPv4 addresses of all the mon_host (or "mon host") lines of a ceph.conf.</summary>
    public static IReadOnlyList<string> ConfHosts(string? conf) =>
        conf is null ? [] : [.. Lines(conf).Where(IsMonHost).SelectMany(l => Hosts(l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..])).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     ceph.conf without the monitors <paramref name="names" /> (their section, up to the next one) or the addresses <paramref name="hosts" />
    ///     in mon_host; the rest is kept as is (line endings, tabs, comments). Unchanged if there is nothing to remove.
    /// </summary>
    public static string WithoutMonitors(string conf, IReadOnlyCollection<string> names, IReadOnlyCollection<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(conf);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(hosts);
        var eol = conf.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var kept = new List<string>();
        var dropping = false;
        foreach (var line in Lines(conf))
        {
            if (SectionName(line) is { } section)
                dropping = section.StartsWith("mon.", StringComparison.Ordinal) && names.Contains(section[4..], StringComparer.Ordinal);
            if (dropping)
                continue;
            kept.Add(IsMonHost(line) ? WithoutHosts(line, hosts) : line);
        }

        // A removed section leaves its preceding blank line: no two blank lines in a row.
        var tidy = new List<string>();
        foreach (var line in kept)
        {
            if (line.Trim().Length == 0 && tidy.Count > 0 && tidy[^1].Trim().Length == 0)
                continue;
            tidy.Add(line);
        }

        var text = string.Join(eol, tidy);
        return conf.EndsWith('\n') && !text.EndsWith('\n') ? text + eol : text;
    }

    /// <summary>
    ///     Consistency discrepancies, in order: ceph.conf, monitors, managers, OSDs. Empty when the monmap was not read (nothing is asserted without
    ///     it). A node whose layout was not read (<see cref="CephNodeLayout.Read" /> false) only gives the ceph.conf discrepancies.
    /// </summary>
    public static IReadOnlyList<CephConsistencyIssue> Check(CephConsistencyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Monmap.Count == 0)
            return [];
        var issues = new List<CephConsistencyIssue>();
        var names = input.Monmap.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var hosts = input.Monmap.Select(m => m.Host).OfType<string>().ToHashSet(StringComparer.Ordinal);

        if (input.Conf is not null && StaleInConf(input.Conf, input.Monmap) is var (sections, addresses) && sections.Count + addresses.Count > 0)
        {
            var parts = sections.Select(n => F(Messages.CephCheck_Conf_Section, n)).Concat(addresses.Select(a => F(Messages.CephCheck_Conf_Address, a)));
            issues.Add(new CephConsistencyIssue
            {
                Id = "conf", Kind = CephIssueKind.ConfStale, Text = Messages.CephCheck_Conf, Detail = F(Messages.CephCheck_Conf_Detail, ObjectList.Block(parts)),
                Repair = CephRepairKind.ConfWrite, RepairText = Messages.CephCheck_Repair_Conf, Blocks = _Every
            });
        }

        var inQuorum = input.Monmap.Count(m => m.InQuorum);
        foreach (var layout in input.Layouts.Where(l => l.Read).OrderBy(l => l.Node, StringComparer.Ordinal))
        {
            foreach (var dir in layout.Dirs.Order(StringComparer.Ordinal))
            {
                var (kind, id) = Split(dir);
                var running = layout.Active.Contains(dir);
                switch (kind)
                {
                    case "mon" when !names.Contains(id) && !running:
                        issues.Add(new CephConsistencyIssue
                        {
                            Id = $"mon-dir:{layout.Node}", Kind = CephIssueKind.MonDirOrphan, Node = layout.Node, Service = dir, Text = F(Messages.CephCheck_MonDir, id, layout.Node),
                            Repair = CephRepairKind.CleanDir, RepairText = Messages.CephCheck_Repair_Dir, Blocks = _SetupOnly
                        });
                        break;
                    case "mgr" when !input.Managers.Contains(id, StringComparer.Ordinal) && !running:
                        issues.Add(new CephConsistencyIssue
                        {
                            Id = $"mgr-dir:{layout.Node}", Kind = CephIssueKind.MgrDirOrphan, Node = layout.Node, Service = dir, Text = F(Messages.CephCheck_MgrDir, id, layout.Node),
                            Repair = CephRepairKind.RestartService, RepairText = Messages.CephCheck_Repair_Restart, Blocks = _SetupOnly
                        });
                        break;
                    case "osd" when input.Osds is { } osds && int.TryParse(id, out var number) && !osds.Contains(number) && !running:
                        issues.Add(new CephConsistencyIssue
                        {
                            Id = $"osd-dir:{layout.Node}:{id}", Kind = CephIssueKind.OsdDirOrphan, Node = layout.Node, Service = dir, Text = F(Messages.CephCheck_OsdDir, id, layout.Node)
                        });
                        break;
                }
            }

            // Monitor of the monmap out of quorum whose service no longer runs on its node (the node bears the name of the monitor).
            foreach (var mon in input.Monmap.Where(m => !m.InQuorum && m.Name == layout.Node && !layout.Active.Contains($"mon.{m.Name}")))
            {
                var enough = CanRemoveMonitor(input.Monmap.Count, inQuorum);
                issues.Add(new CephConsistencyIssue
                {
                    Id = $"mon-stopped:{mon.Name}", Kind = CephIssueKind.MonStopped, Node = layout.Node, Service = $"mon.{mon.Name}", Text = F(Messages.CephCheck_MonStopped, mon.Name, layout.Node),
                    Detail = enough ? null : F(Messages.CephCheck_NoQuorum, mon.Name, inQuorum, input.Monmap.Count),
                    Repair = enough ? CephRepairKind.RecreateMonitor : CephRepairKind.None, RepairText = enough ? Messages.CephCheck_Repair_Recreate : null, Blocks = _SetupOnly
                });
            }
        }

        return issues;
    }

    /// <summary>
    ///     What ceph.conf keeps as leftovers compared with the monmap: [mon.X] sections of missing monitors, and mon_host addresses that no monitor
    ///     bears (compared only if all the monitors of the monmap have their address). Empty: monmap unreadable.
    /// </summary>
    public static (IReadOnlyList<string> Sections, IReadOnlyList<string> Hosts) StaleInConf(string conf, IReadOnlyList<CephMonmapEntry> monmap)
    {
        ArgumentNullException.ThrowIfNull(conf);
        ArgumentNullException.ThrowIfNull(monmap);
        if (monmap.Count == 0)
            return ([], []);
        var names = monmap.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var hosts = monmap.Select(m => m.Host).OfType<string>().ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<string> addresses = monmap.All(m => m.Host is not null) ? [.. ConfHosts(conf).Where(h => !hosts.Contains(h))] : [];
        return ([.. ConfMonitors(conf).Where(n => !names.Contains(n))], addresses);
    }

    /// <summary>
    ///     Reads the output of "ceph-layout": "dir=mon.pve-demo3", "active=mon.pve-demo3", then "layout-end". Without that ending, the reading is
    ///     incomplete: the node is not judged (<see cref="CephNodeLayout.Read" /> false).
    /// </summary>
    public static CephNodeLayout ParseLayout(string node, string? output)
    {
        var dirs = new List<string>();
        var active = new HashSet<string>(StringComparer.Ordinal);
        var complete = false;
        foreach (var raw in (output ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line == "layout-end")
                complete = true;
            else if (line.StartsWith("dir=", StringComparison.Ordinal) && line.Length > 4)
                dirs.Add(line[4..]);
            else if (line.StartsWith("active=", StringComparison.Ordinal) && line.Length > 7)
                active.Add(line[7..]);
        }

        return new CephNodeLayout(node, complete, dirs, active);
    }

    /// <summary>
    ///     Remove a monitor from the monmap then recreate it without losing the quorum: Ceph must respond (more than half of the monitors of the
    ///     monmap in quorum) and at least two must remain once this one is removed. 2 out of 3: yes; 1 out of 2 or 1 out of 3: no.
    /// </summary>
    public static bool CanRemoveMonitor(int monmapCount, int inQuorum) => QuorumMajority.Holds(inQuorum, monmapCount) && inQuorum >= 2;

    /// <summary>The discrepancy prevents this action from starting (unless explicitly decided).</summary>
    public static bool Blocks(CephConsistencyIssue issue, CephGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.Blocks.Contains(gesture);
    }

    /// <summary>Discrepancies that prevent this action.</summary>
    public static IReadOnlyList<CephConsistencyIssue> Blocking(IEnumerable<CephConsistencyIssue> issues, CephGesture gesture) =>
        [.. issues.Where(i => Blocks(i, gesture))];

    /// <summary>Refusal sentence: the blocking discrepancies, separated, with the way to override.</summary>
    public static string RefusalText(IReadOnlyList<CephConsistencyIssue> blocking) =>
        F(Messages.CephCheck_Refused, string.Join(Words.Semicolon, blocking.Select(i => i.Text.TrimEnd('.'))));

    /// <summary>Short name of a service from its folder: "mon.pve-demo3" → ("mon", "pve-demo3").</summary>
    private static (string Kind, string Id) Split(string service) =>
        service.Split('.', 2) is [var kind, var id] ? (kind, id) : (service, "");

    private static IEnumerable<string> Lines(string conf) => conf.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    /// <summary>Name from a "[mon.pve-demo3]" line, null if it is not one.</summary>
    private static string? SectionName(string line)
    {
        var text = line.Trim();
        return text.Length > 2 && text[0] == '[' && text[^1] == ']' ? text[1..^1].Trim() : null;
    }

    /// <summary>"mon_host = …" or "mon host = …" line (not a comment).</summary>
    private static bool IsMonHost(string line) => MonHostKey().IsMatch(line);

    /// <summary>The mon_host line without the entries that carry one of the addresses; the others keep their form, separated by a space.</summary>
    private static string WithoutHosts(string line, IReadOnlyCollection<string> hosts)
    {
        var cut = line.IndexOf('=', StringComparison.Ordinal);
        var value = line[(cut + 1)..];
        var entries = SplitEntries(value);
        var left = entries.Where(e => !Hosts(e).Any(hosts.Contains)).ToList();
        if (left.Count == entries.Count || left.Count == 0)
            return line;
        return new StringBuilder(line[..(cut + 1)]).Append(' ').Append(string.Join(' ', left)).ToString();
    }

    /// <summary>Entries of a mon_host: separated by spaces, commas or semicolons, outside brackets ("[v2:…,v1:…]" stays whole).</summary>
    private static List<string> SplitEntries(string value)
    {
        var entries = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        foreach (var c in value)
        {
            if (c == '[')
                depth++;
            else if (c == ']')
                depth = Math.Max(0, depth - 1);
            if (depth == 0 && (c is ' ' or ',' or ';' or '\t'))
            {
                if (current.Length > 0)
                    entries.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(c);
        }

        if (current.Length > 0)
            entries.Add(current.ToString());
        return entries;
    }

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"^\s*mon[_ ]host\s*=", RegexOptions.CultureInvariant)]
    private static partial Regex MonHostKey();
}
