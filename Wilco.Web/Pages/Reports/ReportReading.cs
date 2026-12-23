namespace Wilco.Pages.Reports;

/// <summary>
///     New reading of a report, announced in the header of the Reports page: in progress (button grayed out, bar), then finished, with the time of
///     the reading when the report knows it (null: that of the home page), and the background reading rate if it is slower than the reports
///     interval (Load: step of the view's history).
/// </summary>
public sealed record ReportReading(bool Running, DateTimeOffset? ReadAt = null, TimeSpan? MinRhythm = null);

/// <summary>VM of the client chosen in a report: datacenter and number of each VM of their pool.</summary>
public sealed record ReportClientVms(string Code, IReadOnlySet<(string DatacenterId, int VmId)> Vms);
