using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: health, audit, load, piloting and report histories": short text of a page of the audit journal, of the load report
///     (without the hour-by-hour heat map), of the files of the "raw data" zip and of the Health readings. One "key: value" line per fact;
///     simple objects go through <see cref="Describe" /> (secrets never returned).
/// </summary>
public static partial class InfraMcpRules
{
    private sealed record AuditPageHead(long? Total, bool? Capped);

    private sealed record LoadHostRow(string Node, double? Cores, double? IowaitPeak, double? IowaitP95, double? LoadAverage, double? LoadPeak, double? RootUsed, double? RootTotal);

    private sealed record LoadCephRow(bool Installed, string? Error, string? Health, long? RawUsed, long? RawTotal, long ReadBytesPerSecond, long WriteBytesPerSecond,
        long ReadOpsPerSecond, long WriteOpsPerSecond, int Osds, int Pools);

    private sealed record LoadBusiestHour(int Day, int Hour, double Average, double Max, DateTimeOffset MaxAt);

    private sealed record LoadDatacenterView
    {
        public string Datacenter { get; init; } = "";
        public string? Error { get; init; }
        public DateTimeOffset? CoveredFrom { get; init; }
        public DateTimeOffset? CoveredTo { get; init; }
        public long? StepSeconds { get; init; }
        // Null for a block reduced to the VMs of a restricted account ("Total VMs: 0" was lying).
        public int? GuestsRead { get; init; }
        public int? GuestsUnread { get; init; }
        public int? GuestsTotal { get; init; }
        public LoadVcpuDto? Cluster { get; init; }
        public LoadBusiestHour? BusiestHour { get; init; }
        public IReadOnlyList<LoadVcpuDto> Nodes { get; init; } = [];
        public IReadOnlyList<LoadSaturatedDto> Saturated { get; init; } = [];
        public IReadOnlyList<LoadCpuGuestDto> CpuGuests { get; init; } = [];
        public IReadOnlyList<LoadMemoryGuestDto> MemoryGuests { get; init; } = [];
        public IReadOnlyList<LoadMemoryNodeDto> MemoryNodes { get; init; } = [];
        public IReadOnlyList<LoadMemoryGuestDto> MemoryAboveAllocated { get; init; } = [];
        public IReadOnlyList<LoadHostRow> Hosts { get; init; } = [];
        public LoadCephRow? Ceph { get; init; }
    }

    /// <summary>An audit journal entry on one line: time, person, action, result, datacenter, object, detail, operation number.</summary>
    public static string AuditLine(AuditEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return LectFacts(LectAt(entry.Timestamp), entry.UserEmail, AuditDisplay.ActionLabel(entry.Action),
            entry.Success ? Messages.Mcp_GuestAudit_Ok : Messages.Mcp_GuestAudit_Failed, entry.DatacenterName,
            string.IsNullOrEmpty(entry.EntityName) ? entry.EntityType : $"{entry.EntityType} {entry.EntityName}",
            entry.Details, entry.OperationNumber is { Length: > 0 } number ? Words.Labeled("N°", number) : null);
    }

    /// <summary>
    ///     Summary of the Administration page: its facts, then each change as a journal line, the detail rendered as on the Audit screen, never
    ///     its raw pieces ("Detail parts : [{"k":"Rights_Audit_PasswordReset"…}]").
    /// </summary>
    public static string AuditSummary(AuditSummaryDto summary, int limit)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var head = Describe(summary with { Changes = [] }, limit);
        return summary.Changes.Count == 0
            ? head
            : head + Environment.NewLine + Words.Labeled($"{DescribeLabel(nameof(summary.Changes))} ({summary.Changes.Count})", "").TrimEnd()
              + Environment.NewLine + Lines([.. summary.Changes], e => "- " + AuditLine(e), limit);
    }

    /// <summary>Page of the audit journal, the most recent first: the count (first page), one line per entry, then the marker of the next page.</summary>
    public static string AuditPageText(AuditPage page, int limit)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Items.Count == 0)
            return Messages.Mcp_List_Empty;
        var head = page.Total is { } total ? Inline(new AuditPageHead(total, page.TotalCapped ? true : null), 0) + Environment.NewLine : "";
        var text = head + Lines([.. page.Items], AuditLine, limit);
        return page.NextCursor is { } next ? text + Environment.NewLine + string.Format(C, Messages.Mcp_L12_AuditOlder, next) : text;
    }

    /// <summary>Load report: one block per datacenter (coverage, vCPU, saturated, RAM, hosts, Ceph), without the heat map: the busiest hour is enough.</summary>
    public static string LoadReportText(LoadReportDto report, int limit)
    {
        ArgumentNullException.ThrowIfNull(report);
        // Labels in the language of the call ("Generated at" included).
        var head = LectFacts(Words.Labeled(PropertyLabel("Timeframe") ?? "Timeframe", report.Timeframe), Words.Labeled(PropertyLabel("Function") ?? "Function", report.Cf),
            report.Node is { Length: > 0 } node ? Words.Labeled(PropertyLabel("Node") ?? "Node", node) : null,
            Words.Labeled(PropertyLabel("GeneratedAt") ?? "Generated at", LectAt(report.GeneratedAt)));
        if (report.Datacenters.Count == 0)
            return head + Environment.NewLine + Messages.Mcp_List_Empty;
        // Block of an account restricted to VMs: says "your VMs only", like the screen.
        var blocks = report.Datacenters.Select(dc => (dc.Partial ? Messages.Mcp_Load_Partial + Environment.NewLine : "") + Describe(LoadDatacenter(dc), limit));
        return head + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, blocks);
    }

    private static LoadDatacenterView LoadDatacenter(LoadDatacenterDto dc) =>
        new()
        {
            Datacenter = dc.DatacenterName,
            Error = dc.Error,
            CoveredFrom = dc.CoveredFrom,
            CoveredTo = dc.CoveredTo,
            StepSeconds = dc.StepSeconds,
            GuestsRead = dc.Partial ? null : dc.GuestsRead,
            GuestsUnread = dc.Partial ? null : dc.GuestsUnread,
            GuestsTotal = dc.Partial ? null : dc.GuestsTotal,
            Cluster = dc.Error is null && !dc.Partial ? dc.Cluster : null,
            BusiestHour = dc.Heatmap.Count == 0 ? null : dc.Heatmap.MaxBy(c => c.Max) is { } cell ? new LoadBusiestHour(cell.Day, cell.Hour, cell.Average, cell.Max, cell.MaxAt) : null,
            Nodes = dc.Nodes,
            Saturated = dc.Saturated,
            CpuGuests = dc.CpuGuests,
            MemoryGuests = dc.Partial ? dc.MemoryGuests : [],
            MemoryNodes = dc.MemoryNodes,
            MemoryAboveAllocated = dc.MemoryAboveAllocated,
            Hosts = [.. dc.Hosts.Select(h => new LoadHostRow(h.Node, h.Cores, h.IowaitPeak, h.IowaitP95, h.LoadAverage, h.LoadPeak, h.RootUsed, h.RootTotal))],
            Ceph = dc.Ceph.Installed || dc.Ceph.Error is not null
                ? new LoadCephRow(dc.Ceph.Installed, dc.Ceph.Error, dc.Ceph.Health, dc.Ceph.RawUsed, dc.Ceph.RawTotal, dc.Ceph.ReadBytesPerSecond, dc.Ceph.WriteBytesPerSecond,
                    dc.Ceph.ReadOpsPerSecond, dc.Ceph.WriteOpsPerSecond, dc.Ceph.Osds.Count, dc.Ceph.Pools.Count)
                : null
        };

    private sealed record HistoryOpenRow(string DatacenterId, string? Node, int? VmId, string VulnerabilityId, DateTimeOffset FirstSeen);

    private sealed record HistoryFixedRow(string DatacenterId, string? Node, int? VmId, string? GuestName, string VulnerabilityId, string? Cve, string Package,
        string Version, VulnerabilitySeverity Severity, DateTimeOffset FirstSeen, DateTimeOffset FixedAt);

    private sealed record HistoryView(IReadOnlyList<HistoryOpenRow> Open, IReadOnlyList<HistoryFixedRow> Fixed, DateTimeOffset? Since);

    /// <summary>
    ///     Vulnerability history: a node (internal negative number, <see cref="HostSoftwareRules.NodeKey" />) is read by its name
    ///     (<paramref name="nodeName" />: datacenter, number → name; failing that the name noted at the fix, then "node"), never by this number.
    /// </summary>
    public static string VulnerabilityHistory(VulnerabilityHistoryDto history, Func<string, int, string?> nodeName, int limit)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(nodeName);
        string? Node(string dc, int id, string? known = null) =>
            HostSoftwareRules.IsNode(id) ? nodeName(dc, id) ?? (string.IsNullOrEmpty(known) ? Messages.Mcp_Vuln_Node : known) : null;
        int? Vm(int id) => HostSoftwareRules.IsNode(id) ? null : id;
        return Describe(new HistoryView(
            [.. history.Open.Select(o => new HistoryOpenRow(o.DatacenterId, Node(o.DatacenterId, o.VmId), Vm(o.VmId), o.VulnerabilityId, o.FirstSeen))],
            [.. history.Fixed.Select(f => new HistoryFixedRow(f.DatacenterId, Node(f.DatacenterId, f.VmId, f.GuestName), Vm(f.VmId),
                HostSoftwareRules.IsNode(f.VmId) ? null : f.GuestName, f.VulnerabilityId, f.Cve, f.Package, f.Version, f.Severity, f.FirstSeen, f.FixedAt))],
            history.Since), limit);
    }

    /// <summary>"Raw data" zip of the load report: one line per file (name, lines, size).</summary>
    public static string LoadRawFiles(IReadOnlyCollection<(string Name, int Lines, long Bytes)> files, int limit) =>
        Lines(files, f => LectFacts(Words.Labeled("File", f.Name), Words.Labeled("Lines", f.Lines), Words.Labeled("Size", DisplayFormat.Bytes(f.Bytes))), limit);

    /// <summary>A file of the zip: its name, then its first <paramref name="limit" /> lines (the header first).</summary>
    public static string LoadRawFile(string name, IReadOnlyList<string> lines, int limit)
    {
        var shown = lines.Take(limit);
        var text = Words.Labeled("File", name) + Environment.NewLine + string.Join(Environment.NewLine, shown);
        return lines.Count > limit ? text + Environment.NewLine + string.Format(C, Messages.Mcp_List_More, lines.Count - limit) : text;
    }
}
