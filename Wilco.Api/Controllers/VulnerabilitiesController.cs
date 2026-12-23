using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Versions and vulnerabilities (Reports › Vulnerabilities, Installed and Services): software of the VMs read with their services, OSV
///     vulnerabilities and end of support from endoflife.date, according to the last reading done in the background. Read-only.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class VulnerabilitiesController(IVulnerabilityService vulnerabilities, IVulnerabilityScanService scan, IJobRunner jobs, ICurrentUserAccessor users,
    ISettingsService settings, IAuditRepository audit, IAccessContext access)
    : ControllerBase
{
    /// <summary>Vulnerabilities report of the visible VMs: by software, by VM, VMs not read, state of the databases.</summary>
    /// <response code="200">Report, according to the last reading.</response>
    [HttpGet("api/vulnerabilities")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<VulnerabilityReportDto>>> GetReportAsync(CancellationToken ct) =>
        Ok(ApiResponse<VulnerabilityReportDto>.Ok(await ReportAsync(ct)));

    /// <summary>
    ///     "My VMs" (Reports › Vulnerabilities): the visible running VMs that the caller created with wilco (New VM, Clone, Lab, Restore),
    ///     read from the audit log. A VM created in Proxmox, or before the log, has no known creator.
    /// </summary>
    /// <response code="200">Their visible VMs.</response>
    [HttpGet("api/vulnerabilities/mine")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<MyGuestsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyGuestsDto>>> GetMineAsync(CancellationToken ct)
    {
        var rows = await audit.GetGuestCreationsAsync((int)settings.GetInteger(FaillesSettings.CreatorsEntries), ct);
        // "View as": the VMs of the person viewed, like their passkeys or keys.
        var mine = GuestCreatorRules.CreatedBy(rows, access.Current is { ViewAs: true } seen ? seen.PrincipalId : users.Current.Id);
        var visible = await vulnerabilities.GetVisibleGuestsAsync(ct);
        return Ok(ApiResponse<MyGuestsDto>.Ok(new MyGuestsDto { Guests = [.. visible.Where(g => mine.Contains((g.DatacenterId, g.VmId)))] }));
    }

    /// <summary>
    ///     "Scan all VMs and LXCs": reads again the software of the visible VMs and LXCs (one step per datacenter), then queries the vulnerability
    ///     databases; a job followed in Tasks. Read-only, like "Read again".
    /// </summary>
    /// <response code="200">Scan started: number of VMs and LXCs read again, job number.</response>
    /// <response code="400">No running VM or LXC to read again.</response>
    /// <response code="409">A scan, or the background reading of the VMs, is already running.</response>
    [HttpPost("api/vulnerabilities/scan")]
    [ReadOnlyAction]
    [EnableRateLimiting("bulk")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityScanStartDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<VulnerabilityScanStartDto>>> ScanAsync(CancellationToken ct) =>
        Ok(ApiResponse<VulnerabilityScanStartDto>.Ok(await scan.StartAsync(users.Current, ct)));

    /// <summary>Reads the databases (OSV, endoflife.date) again right away: "Retry" of an unreachable database. Changes nothing.</summary>
    /// <response code="200">Report read again; a database that is still unreachable keeps its last reading, dated.</response>
    [HttpPost("api/vulnerabilities/refresh")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<VulnerabilityReportDto>>> RefreshAsync(CancellationToken ct)
    {
        // A re-reading job in the name of the caller, seen in Tasks.
        await jobs.RunReadAsync(Messages.ReportRead_Vulnerabilities, users.Current,
            [(Messages.ReportRead_VulnerabilitiesStep, token => vulnerabilities.RefreshAsync(all: true, token))], ct);
        return Ok(ApiResponse<VulnerabilityReportDto>.Ok(await ReportAsync(ct)));
    }

    /// <summary>Vulnerabilities and packages that are muted, with their reason and review date.</summary>
    /// <response code="200">Mutes, past or not.</response>
    [HttpGet("api/vulnerabilities/mutes")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<VulnerabilityMuteDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<VulnerabilityMuteDto>>>> GetMutesAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<VulnerabilityMuteDto>>.Ok(await vulnerabilities.GetMutesAsync(ct)));

    /// <summary>
    ///     Mutes a vulnerability without a published fix or a whole package, on all VMs: it no longer counts until the review date, or
    ///     earlier if a fix is released. Mandatory reason; logged in the audit. Touches no VM.
    /// </summary>
    /// <response code="200">Mute saved (the one with the same target replaced).</response>
    /// <response code="400">Target or reason missing, review date outside the configured bounds.</response>
    [HttpPost("api/vulnerabilities/mutes")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MuteVulnerabilities)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityMuteDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<VulnerabilityMuteDto>>> MuteAsync([FromBody] VulnerabilityMuteRequest request, CancellationToken ct) =>
        Ok(ApiResponse<VulnerabilityMuteDto>.Ok(await vulnerabilities.MuteAsync(users.Current, request, ct)));

    /// <summary>Lifts a mute: the vulnerability or package counts again. Logged in the audit.</summary>
    /// <response code="200">Mute lifted.</response>
    /// <response code="404">Unknown mute.</response>
    [HttpDelete("api/vulnerabilities/mutes/{id:long}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MuteVulnerabilities)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityMuteDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<VulnerabilityMuteDto>>> UnmuteAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<VulnerabilityMuteDto>.Ok(await vulnerabilities.UnmuteAsync(users.Current, id, ct)));

    /// <summary>The report, each row as a short list (setting), and the reason for greying out "Scan all VMs and LXCs".</summary>
    private async Task<VulnerabilityReportDto> ReportAsync(CancellationToken ct)
    {
        var report = await vulnerabilities.GetReportAsync(ct);
        var limit = (int)settings.GetInteger(FaillesSettings.ShortList);
        return report with { ScanBlocked = scan.Blocked, Software = [.. report.Software.Select(r => VulnerabilityListRules.Trim(r, limit))] };
    }

    /// <summary>Engine and version, exposed version and risk of each port of the visible VMs (Reports › Services).</summary>
    /// <response code="200">One entry per VM with a port that carries a recognised software.</response>
    [HttpGet("api/vulnerabilities/ports")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>>> GetPortsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>.Ok(await vulnerabilities.GetPortsAsync(ct)));

    /// <summary>All the software of the visible VMs, or a searched package arranged by version (Reports › Installed).</summary>
    /// <param name="q">Name of the package, or part of it; empty: the list of everything.</param>
    /// <param name="dc">Datacenters (identifiers, to repeat); none: all.</param>
    /// <param name="os">Systems ("Linux", "Debian 12", to repeat); none: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Versions found, their systems and their VMs.</response>
    [HttpGet("api/installed")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<InstalledSearchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<InstalledSearchDto>>> SearchAsync([FromQuery] string? q, [FromQuery] string[]? dc, [FromQuery] string[]? os,
        CancellationToken ct) =>
        Ok(ApiResponse<InstalledSearchDto>.Ok(await vulnerabilities.SearchAsync(q?.Length > 100 ? q[..100] : q, Capped(dc), Capped(os), ct)));

    /// <summary>Filters of Installed read from the address: 50 values of 100 characters at most.</summary>
    private static string[] Capped(string[]? values) => [.. (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Take(50).Select(v => v.Length > 100 ? v[..100] : v)];
}

/// <summary>Software of a VM (VM page › Software): what is running, installed packages, vulnerabilities and what to do. Read-only.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/software")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest, WholeDatacenterReaders = true)]
public sealed class GuestSoftwareController(IVulnerabilityService vulnerabilities, ISettingsService settings) : ControllerBase
{
    /// <summary>
    ///     Software of the VM according to the last reading (or the reason it is not read); their vulnerabilities as a short list (known attacks and
    ///     the first ones, setting "rows of the short list"), counts made over all of them.
    /// </summary>
    /// <response code="200">Software and packages.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<GuestSoftwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestSoftwareDto>>> GetAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestSoftwareDto>.Ok(VulnerabilityListRules.Trim(await vulnerabilities.GetGuestAsync(datacenterId, vmId, ct),
            (int)settings.GetInteger(FaillesSettings.ShortList))));

    /// <summary>All the vulnerabilities of the VM ("More detail"): one page, filtered and sorted; never all at once.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM number.</param>
    /// <param name="q">Searched text (number, package or KB, summary).</param>
    /// <param name="severity">Severities kept (repeated parameter); empty: all.</param>
    /// <param name="kev">Known attacks only.</param>
    /// <param name="fixable">Fixable ones only.</param>
    /// <param name="package">Packages, software or KBs kept (repeated parameter); empty: all.</param>
    /// <param name="sort">Sort column.</param>
    /// <param name="desc">Descending sort.</param>
    /// <param name="page">Page, starting at 1.</param>
    /// <param name="size">Rows per page (10 to 200).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The page, the counts and the packages or KBs of the filter.</response>
    [HttpGet("vulnerabilities")]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<VulnerabilityPageDto>>> GetVulnerabilitiesAsync(string datacenterId, int vmId, [FromQuery] string? q,
        [FromQuery] VulnerabilitySeverity[]? severity, [FromQuery] bool kev, [FromQuery] bool fixable, [FromQuery] string[]? package,
        [FromQuery] VulnerabilitySort sort = VulnerabilitySort.Severity, [FromQuery] bool desc = true, [FromQuery] int page = 1, [FromQuery] int size = 50,
        CancellationToken ct = default)
    {
        var query = new VulnerabilityTableQuery
        {
            Search = q?.Length > 100 ? q[..100] : q, Severities = severity?.Distinct().Take(10).ToList() ?? [], Exploited = kev, Fixable = fixable,
            Packages = package?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Length > 200 ? p[..200] : p).Distinct().Take(50).ToList() ?? [],
            Sort = sort, Descending = desc, Page = page, Size = size
        };
        var read = await vulnerabilities.GetGuestAsync(datacenterId, vmId, ct);
        return Ok(ApiResponse<VulnerabilityPageDto>.Ok(VulnerabilityListRules.Page(VulnerabilityListRules.Rows(read), query)));
    }
}
