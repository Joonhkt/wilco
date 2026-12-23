using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: report mail, reports and vulnerabilities". Reads only: each tool takes over the checks of an
///     API action (<see cref="McpMirrorAttribute" />) and calls the same service. The re-reads and the scan are
///     <c>[ReadOnlyAction]</c> actions of the API: they read Proxmox and the VMs without changing anything there, in a job in the caller's name.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectSante2McpTools(
    InfraMcpGate gate,
    IReportMailService reportMail,
    IReportsService reports,
    IBackupsReportService backups,
    IJobRunner jobs,
    IVulnerabilityService vulnerabilities,
    IVulnerabilityScanService scan,
    ISettingsService settings,
    IAuditRepository audit,
    ILogger<LectSante2McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "get_report_mail", Title = "Get the report mail", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The report mail as saved (or the default one): layout, keywords with their values on the latest figures, places, public address set or not, last scheduled send. Nothing is sent.")]
    [McpMirror(typeof(ReportMailController), nameof(ReportMailController.GetAsync))]
    public Task<string> GetReportMailAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await reportMail.GetAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_report_summary", Title = "Get the reports home", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tiles of the Reports home on the datacenters I read in full: DR capacity, updates, Ceph and PGs, network and tunnels. A tile is empty when it is not read yet since the start.")]
    [McpMirror(typeof(ReportsController), nameof(ReportsController.GetSummaryAsync))]
    public Task<string> GetReportSummaryAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var summary = await reports.GetSummaryAsync(ct);
            return ReportTiles.NoDatacenter(summary) ? Messages.Mcp_Reports_NoDatacenter : InfraMcpRules.Describe(summary, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "refresh_report_backups", Title = "Read the backups report again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Reads the Backups report again now (at most once per delay set in the settings, else the last reading is returned), as a job seen in Tasks, then returns it. Reads only, nothing is changed.")]
    [McpMirror(typeof(ReportsController), nameof(ReportsController.RefreshBackupsAsync))]
    public Task<string> RefreshReportBackupsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            // Like the API: a re-read job in the caller's name, the response arrives when it ends.
            BackupsReportDto? report = null;
            await jobs.RunReadAsync(Messages.ReportRead_Backups, Gate.User,
                [(Messages.ReportRead_BackupsStep, async token => report = await backups.GetAsync(true, token))], ct);
            return InfraMcpRules.Backups(report!, null, null, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "refresh_report", Title = "Read a report again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Reads the DR capacity ('pra') or the updates ('updates') report again on the datacenters I read in full, as a job seen in Tasks (one step per datacenter). Returns the finished job. Reads only.")]
    [McpMirror(typeof(ReportsController), nameof(ReportsController.RefreshAsync))]
    public Task<string> RefreshReportAsync([Description("Report to read again: pra or updates.")] [Required] [AllowedValues("pra", "updates")] string report,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await reports.RefreshReportAsync(report, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_vulnerability_mine", Title = "Get the VMs I created", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The running VMs I can see that I created with the application (New VM, Clone, Lab, Restore), read in the audit log. A VM created in Proxmox, or before the log, has no known creator.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.GetMineAsync))]
    public Task<string> GetVulnerabilityMineAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var rows = await audit.GetGuestCreationsAsync((int)settings.GetInteger(FaillesSettings.CreatorsEntries), ct);
            var mine = GuestCreatorRules.CreatedBy(rows, Gate.User.Id);
            var visible = await vulnerabilities.GetVisibleGuestsAsync(ct);
            return InfraMcpRules.Describe(new MyGuestsDto { Guests = [.. visible.Where(g => mine.Contains((g.DatacenterId, g.VmId)))] }, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "scan_vulnerability", Title = "Scan the VMs for vulnerabilities", ReadOnly = true, Idempotent = false, OpenWorld = false)]
    [Description("Reads the software of all running VMs and containers I can see again (one step per datacenter), then asks the vulnerability databases, as a job seen in Tasks. Returns the job id. Reads only.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.ScanAsync))]
    public Task<string> ScanVulnerabilityAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.VulnerabilityScanStarted(await scan.StartAsync(Gate.User, ct)), ct);

    [McpServerTool(Name = "refresh_vulnerability", Title = "Read the vulnerability databases again", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Reads the vulnerability databases (OSV, endoflife.date) again now, as a job seen in Tasks, then returns the report. A database still unreachable keeps its last reading, dated. Reads only.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.RefreshAsync))]
    public Task<string> RefreshVulnerabilityAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            // Like the API: a re-read job in the caller's name, then the report.
            await jobs.RunReadAsync(Messages.ReportRead_Vulnerabilities, Gate.User,
                [(Messages.ReportRead_VulnerabilitiesStep, token => vulnerabilities.RefreshAsync(all: true, token))], ct);
            return InfraMcpRules.Vulnerabilities(await vulnerabilities.GetReportAsync(ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_vulnerability_mutes", Title = "List the muted vulnerabilities", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Vulnerabilities and packages put on hold, with their reason and the date they are reviewed (they count again after it), past or not.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.GetMutesAsync))]
    public Task<string> GetVulnerabilityMutesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await vulnerabilities.GetMutesAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_vulnerability_ports", Title = "Get the software behind the open ports", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Engine and version, exposed version and risk of each port of the VMs I can see (Reports > Services), one entry per VM with a recognised software on a port.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.GetPortsAsync))]
    public Task<string> GetVulnerabilityPortsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await vulnerabilities.GetPortsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_vulnerability_search", Title = "Search the installed software", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every software installed on the VMs I can see, or one package searched by name and ranked by version with its systems and VMs (Reports > Installed). Last reading, nothing is read again.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.SearchAsync))]
    public Task<string> GetVulnerabilitySearchAsync([Description("Package name, or part of it. Omit for the whole list.")] [MaxLength(100)] string? query = null,
        [Description("Only these datacenters (ids, at most 50). Omit for all.")] [MaxLength(50)] string[]? datacenters = null,
        [Description("Only these systems, like 'Linux' or 'Debian 12' (at most 50). Omit for all.")] [MaxLength(50)] string[]? systems = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await vulnerabilities.SearchAsync(query?.Length > 100 ? query[..100] : query,
            InfraMcpRules.InstalledFilter(datacenters), InfraMcpRules.InstalledFilter(systems), ct), InfraMcpRules.Limit(limit)), ct);
}
