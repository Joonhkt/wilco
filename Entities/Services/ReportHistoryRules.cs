using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Reports in the database, pure core: vulnerabilities taken from the analysis of a VM, difference between two runs (new, seen again, fixed),
///     backup coverage per VM, fingerprint of a result (an identical run extends the run) and purge date.
/// </summary>
public static class ReportHistoryRules
{
    /// <summary>A vulnerability seen in a VM: key (VM, vulnerability, package) and what is kept.</summary>
    public sealed record Finding(string DatacenterId, int VmId, string GuestName, string VulnerabilityId, string? Cve, string Package, string Version,
        VulnerabilitySeverity Severity, double? Score)
    {
        public (string, int, string, string) Key => (DatacenterId, VmId, VulnerabilityId, Package);
    }

    /// <summary>Characters kept by the database for a vulnerability and a package: the comparison uses the names as they are saved.</summary>
    public const int VulnerabilityMax = 128, PackageMax = 200;

    /// <summary>Vulnerability open in the database: its line number and its key.</summary>
    public sealed record OpenFinding(long Id, string DatacenterId, int VmId, string VulnerabilityId, string Package)
    {
        public (string, int, string, string) Key => (DatacenterId, VmId, VulnerabilityId, Package);
    }

    /// <summary>Difference of a run: vulnerabilities to create, open lines seen again, open lines fixed (VM read again without them).</summary>
    public sealed record FindingsDiff(IReadOnlyList<Finding> New, IReadOnlyList<long> Seen, IReadOnlyList<long> Fixed);

    /// <summary>Coverage of a VM at reading time.</summary>
    public sealed record Coverage(string DatacenterId, string DatacenterName, int VmId, string Name, BackupCoverageState State, DateTimeOffset? LastBackup);

    /// <summary>Vulnerabilities counted for an analyzed VM (running software and packages; not those set aside), one per (vulnerability, package).</summary>
    public static IReadOnlyList<Finding> Findings(GuestSoftwareDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        var found = new Dictionary<(string, int, string, string), Finding>();

        void Add(string package, string version, IEnumerable<VulnerabilityDto> vulnerabilities)
        {
            foreach (var v in vulnerabilities)
            {
                var id = string.IsNullOrWhiteSpace(v.Id) ? v.OsvId : v.Id;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(package))
                    continue;
                var finding = new Finding(guest.DatacenterId, guest.VmId, guest.Name, TextRules.Cut(id, VulnerabilityMax), CveOf(v), TextRules.Cut(package, PackageMax), version, v.Severity,
                    v.Score);
                found.TryAdd(finding.Key, finding);
            }
        }

        foreach (var s in guest.Software)
            Add(s.Package ?? s.Name, s.PackageVersion ?? s.Version, s.Vulnerabilities);
        foreach (var p in guest.Packages)
            Add(p.Source ?? p.Name, p.Version, p.Vulnerabilities);
        return [.. found.Values];
    }

    /// <summary>CVE number of a vulnerability (identifier or OSV number that is one), null otherwise.</summary>
    public static string? CveOf(VulnerabilityDto vulnerability)
    {
        ArgumentNullException.ThrowIfNull(vulnerability);
        return vulnerability.Id.StartsWith("CVE-", StringComparison.OrdinalIgnoreCase) ? vulnerability.Id
            : vulnerability.OsvId.StartsWith("CVE-", StringComparison.OrdinalIgnoreCase) ? vulnerability.OsvId : null;
    }

    /// <summary>
    ///     Difference between the vulnerabilities open in the database and those of the run: an absent vulnerability is fixed only if its VM was
    ///     read again in this
    ///     run (VM stopped, unreadable or deleted: we do not know, the line stays open).
    /// </summary>
    public static FindingsDiff Diff(IReadOnlyCollection<OpenFinding> open, IReadOnlyCollection<Finding> current, IReadOnlySet<(string DatacenterId, int VmId)> read)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(read);
        var now = current.Select(f => f.Key).ToHashSet();
        var known = open.Select(o => o.Key).ToHashSet();
        return new FindingsDiff(
            [.. current.Where(f => !known.Contains(f.Key))],
            [.. open.Where(o => now.Contains(o.Key)).Select(o => o.Id)],
            [.. open.Where(o => !now.Contains(o.Key) && read.Contains((o.DatacenterId, o.VmId))).Select(o => o.Id)]);
    }

    /// <summary>State of a line of a VM with no package read (rpm blocked, unreadable system): "not read", never "no vulnerability".</summary>
    public const string UnreadState = "unread";

    /// <summary>State of an analyzed VM: "unread" if its packages could not be read (reason in <c>Notice</c>), otherwise its worst severity.</summary>
    public static string VulnerabilityState(GuestSoftwareDto analysis, IReadOnlyCollection<Finding> findings)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(findings);
        return analysis.Notice is not null && analysis.Packages.Count == 0 && findings.Count == 0 ? UnreadState : WorstState(findings);
    }

    /// <summary>
    ///     Counters of a datacenter: VMs read (those of the report: "VMs read"), including <paramref name="unread" /> with no package read (counter
    ///     only if there are some), vulnerabilities per severity (counted once per VM, vulnerability and package).
    /// </summary>
    public static IReadOnlyDictionary<string, int> VulnerabilityCounters(int guests, IReadOnlyCollection<Finding> findings, int unread = 0)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var counters = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["guests"] = guests, ["findings"] = findings.Count,
            ["critical"] = findings.Count(f => f.Severity == VulnerabilitySeverity.Critical),
            ["high"] = findings.Count(f => f.Severity == VulnerabilitySeverity.High),
            ["medium"] = findings.Count(f => f.Severity == VulnerabilitySeverity.Medium),
            ["low"] = findings.Count(f => f.Severity is VulnerabilitySeverity.Low or VulnerabilitySeverity.Unknown)
        };
        if (unread > 0)
            counters[UnreadState] = unread;
        return counters;
    }

    /// <summary>Worst severity of a VM (state key of a line), "none" without a vulnerability.</summary>
    public static string WorstState(IEnumerable<Finding> findings)
    {
        var worst = findings.Select(f => (VulnerabilitySeverity?)f.Severity).Max();
        return worst switch
        {
            null => "none",
            VulnerabilitySeverity.Critical => "critical",
            VulnerabilitySeverity.High => "high",
            VulnerabilitySeverity.Medium => "medium",
            _ => "low"
        };
    }

    /// <summary>
    ///     Coverage of each VM counted by the Backups report (same rules: planned datacenter, VM taken into account, prefixes left out):
    ///     up to date, late (taken by a backup) or taken by none.
    /// </summary>
    public static IReadOnlyList<Coverage> BackupCoverage(BackupsReportInput input, DateTimeOffset now, int noBackupHours)
    {
        ArgumentNullException.ThrowIfNull(input);
        var unplanned = input.UnplannedDatacenters.ToHashSet(StringComparer.Ordinal);
        var latest = BackupsReportRules.Latest(input.Copies);
        var jobs = input.Jobs.Where(j => j.Job.Enabled).ToList();
        var guests = input.Guests.Where(g => !unplanned.Contains(g.DatacenterId) && BackupsReportRules.Counts(g, jobs, input.PbsNames, input.SkippedPrefixes)).ToList();
        DateTimeOffset? Last(GuestSummary g) => latest.TryGetValue((g.DatacenterId, g.VmId), out var c) ? c.At : null;
        var late = BackupsReportRules.Late(guests, Last, jobs, (_, _) => null, input.PbsNames, now, noBackupHours, input.SkippedPrefixes)
            .ToDictionary(l => (l.DatacenterId, l.VmId));
        return
        [
            .. guests.Select(g => new Coverage(g.DatacenterId, g.DatacenterName, g.VmId, g.Name,
                late.TryGetValue((g.DatacenterId, g.VmId), out var l) ? l.Job is null ? BackupCoverageState.Uncovered : BackupCoverageState.Late : BackupCoverageState.Protected,
                Last(g)))
        ];
    }

    /// <summary>Coverage counters of a datacenter.</summary>
    public static IReadOnlyDictionary<string, int> BackupCounters(IReadOnlyCollection<Coverage> coverage)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        return new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["guests"] = coverage.Count, ["protected"] = coverage.Count(c => c.State == BackupCoverageState.Protected),
            ["late"] = coverage.Count(c => c.State == BackupCoverageState.Late), ["uncovered"] = coverage.Count(c => c.State == BackupCoverageState.Uncovered)
        };
    }

    /// <summary>State key of a coverage.</summary>
    public static string StateKey(BackupCoverageState state) => state switch
    {
        BackupCoverageState.Protected => "protected",
        BackupCoverageState.Late => "late",
        _ => "uncovered"
    };

    /// <summary>Update counters of a datacenter: nodes, pending packages, requested reboots, unread nodes.</summary>
    public static IReadOnlyDictionary<string, int> UpdateCounters(IReadOnlyCollection<NodeUpdatesDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["nodes"] = nodes.Count, ["packages"] = nodes.Sum(n => n.Packages.Count), ["reboot"] = nodes.Count(n => n.RebootRequired),
            ["unread"] = nodes.Count(n => n.Error is not null)
        };
    }

    /// <summary>Update lines: a node, its state ("error", "updates", "uptodate") and its pending packages.</summary>
    public static IReadOnlyList<ReportRunItemDto> UpdateItems(IEnumerable<NodeUpdatesDto> nodes) =>
    [
        .. nodes.Select(n => new ReportRunItemDto
        {
            Key = n.Node, Name = n.Node, State = n.Error is not null ? "error" : n.Packages.Count > 0 ? "updates" : "uptodate", Count = n.Packages.Count
        })
    ];

    /// <summary>DR counters of a datacenter: nodes, survives the loss of a node (1/0).</summary>
    public static IReadOnlyDictionary<string, int> CapacityCounters(CapacityReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var counters = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["nodes"] = report.Nodes.Count };
        // Room for every VM but a quorum that could not be read: neither "survives" nor "does not survive".
        if (report.Verdict != NodeLossVerdict.Absorbed || (report.Quorum.HasQuorum is not null && report.Quorum.NodeLossBreaksQuorum is not null))
            counters["survives"] = report.SurvivesNodeLoss ? 1 : 0;
        return counters;
    }

    /// <summary>Ceph counters of a datacenter: present (1/0), OSD (total, up, in), alerts.</summary>
    public static IReadOnlyDictionary<string, int> CephCounters(CephReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["available"] = report.Available ? 1 : 0, ["osds"] = report.OsdsTotal, ["osdsUp"] = report.OsdsUp, ["osdsIn"] = report.OsdsIn,
            ["checks"] = report.HealthChecks.Count
        };
    }

    /// <summary>Fingerprint of a result (canonical text: counters, lines, snapshot), 32 hexadecimal characters.</summary>
    public static string Hash(string payload) => TextRules.Sha256Hex(payload ?? "")[..32];

    /// <summary>Does a run extend the last run (same result, same outcome) instead of writing a new one?</summary>
    public static bool Extends(string? previousHash, ReportRunStatus? previousStatus, string hash, ReportRunStatus status) =>
        previousHash is not null && previousStatus == status && string.Equals(previousHash, hash, StringComparison.Ordinal);

    /// <summary>Date before which history is purged (set retention, at least one day).</summary>
    public static DateTimeOffset Cutoff(DateTimeOffset now, long days) => now.AddDays(-Math.Max(1, days));

    /// <summary>Purge due: never done, or done on a day (local) other than <paramref name="now" />.</summary>
    public static bool PurgeDue(DateTimeOffset? lastPurge, DateTimeOffset now) => lastPurge is not { } last || last.Date != now.Date;
}
