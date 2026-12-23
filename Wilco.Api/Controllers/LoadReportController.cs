using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using static Entities.Services.TextRules;

namespace Wilco.Api.Controllers;

/// <summary>Reports › Load and optimization: facts drawn from the Proxmox RRD, without recommendation. Read-only, without operation number.</summary>
[ApiController]
[Route("api/reports/load")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class LoadReportController(ILoadReportService report, LoadReportEtaStore eta, LoadReportProgressStore progress, TimeProvider time) : ControllerBase
{
    /// <summary>
    ///     vCPU, heat map, saturated VMs, RAM, hosts and Ceph of the datacenters the caller reads entirely: one block per datacenter, never
    ///     a sum across datacenters. Reads the RRD of each node and VM (same computation as the MCP tool get_peaks).
    /// </summary>
    /// <param name="datacenter">A single datacenter; without: all those the caller reads.</param>
    /// <param name="node">One or more nodes, comma-separated; without: all.</param>
    /// <param name="timeframe">hour, day, week, month (default) or year.</param>
    /// <param name="cf">MAX (default) or AVERAGE.</param>
    /// <param name="readId">Reading identifier chosen by the page, to follow the steps (<c>progress</c>); without: no tracking.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<LoadReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LoadReportDto>>> GetAsync([FromQuery] [MaxLength(64)] string? datacenter, [FromQuery] [MaxLength(1024)] string? node,
        [FromQuery] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [FromQuery] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX", [FromQuery] [MaxLength(64)] string? readId = null, CancellationToken ct = default) =>
        Ok(ApiResponse<LoadReportDto>.Ok(await TimedAsync(datacenter, timeframe, false, readId, () => report.GetAsync(NullIfBlank(datacenter), NullIfBlank(node), timeframe, cf, false, ct))));

    /// <summary>
    ///     Refresh button: like the report, but the hardware of these datacenters kept in memory (Redfish, SSH of each node) is forgotten and
    ///     read again. Open to any reader, hence the "strict" limit.
    /// </summary>
    /// <param name="datacenter">A single datacenter; without: all those the caller reads.</param>
    /// <param name="node">One or more nodes, comma-separated; without: all.</param>
    /// <param name="timeframe">hour, day, week, month (default) or year.</param>
    /// <param name="cf">MAX (default) or AVERAGE.</param>
    /// <param name="readId">Reading identifier chosen by the page, to follow the steps (<c>progress</c>); without: no tracking.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report.</response>
    /// <response code="404">Unknown datacenter.</response>
    /// <response code="429">Too many re-reads.</response>
    [HttpGet("refresh")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LoadReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LoadReportDto>>> RefreshAsync([FromQuery] [MaxLength(64)] string? datacenter, [FromQuery] [MaxLength(1024)] string? node,
        [FromQuery] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [FromQuery] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX", [FromQuery] [MaxLength(64)] string? readId = null, CancellationToken ct = default) =>
        Ok(ApiResponse<LoadReportDto>.Ok(await TimedAsync(datacenter, timeframe, true, readId, () => report.GetAsync(NullIfBlank(datacenter), NullIfBlank(node), timeframe, cf, true, ct))));

    /// <summary>"Raw data" zip of the same report: inventaire.csv, vm-metrics.csv, node-metrics.csv, ceph.csv, source.txt. No token or secret.</summary>
    /// <param name="datacenter">A single datacenter; without: all (one folder each).</param>
    /// <param name="node">One or more nodes, comma-separated; without: all.</param>
    /// <param name="timeframe">hour, day, week, month (default) or year.</param>
    /// <param name="cf">MAX (default) or AVERAGE.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The zip.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("raw")]
    [Produces("application/zip")]
    [ProducesResponseType(typeof(IActionResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRawAsync([FromQuery] [MaxLength(64)] string? datacenter, [FromQuery] [MaxLength(1024)] string? node,
        [FromQuery] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [FromQuery] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX", CancellationToken ct = default) =>
        new StreamedZipResult(await report.ExportAsync(NullIfBlank(datacenter), NullIfBlank(node), timeframe, cf, ct), $"charge-{timeframe}-{cf}-{time.GetUtcNow():yyyy-MM-dd-HHmm}.zip");

    /// <summary>Expected loading time (progress bar of the page): median of the last readings with the same key, otherwise the duration from the catalog.</summary>
    /// <param name="datacenter">A single datacenter; without: all.</param>
    /// <param name="timeframe">hour, day, week, month (default) or year.</param>
    /// <param name="refresh">Refresh button (also reads the hardware again).</param>
    /// <response code="200">Expected seconds.</response>
    [HttpGet("eta")]
    [ProducesResponseType(typeof(ApiResponse<LoadReportEtaDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<LoadReportEtaDto>> GetEta([FromQuery] [MaxLength(64)] string? datacenter,
        [FromQuery] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month", [FromQuery] bool refresh = false) =>
        Ok(ApiResponse<LoadReportEtaDto>.Ok(new LoadReportEtaDto(eta.Seconds(NullIfBlank(datacenter), timeframe, refresh))));

    /// <summary>Real steps of reading <paramref name="readId" />: rank out of total, step, progress, failure, remaining time. Unknown: <c>known</c> false.</summary>
    /// <param name="readId">Identifier given to the report reading.</param>
    /// <response code="200">Steps.</response>
    [HttpGet("progress")]
    [ProducesResponseType(typeof(ApiResponse<LoadReportProgressDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<LoadReportProgressDto>> GetProgress([FromQuery] [MaxLength(64)] string? readId) =>
        Ok(ApiResponse<LoadReportProgressDto>.Ok(progress.Snapshot(readId)));

    private async Task<LoadReportDto> TimedAsync(string? datacenter, string timeframe, bool refresh, string? readId, Func<Task<LoadReportDto>> read)
    {
        using var scope = progress.Begin(readId, eta.Seconds(NullIfBlank(datacenter), timeframe, refresh));
        var watch = Stopwatch.StartNew();
        var result = await read();
        eta.Record(NullIfBlank(datacenter), timeframe, refresh, watch.Elapsed);
        return result;
    }
}

/// <summary>The zip is sent in the response as it is written, file by file: never built entirely in memory.</summary>
internal sealed class StreamedZipResult(LoadRawExport export, string fileName) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.ContentType = "application/zip";
        response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = fileName }.ToString();
        await export.WriteToAsync(response.Body, context.HttpContext.RequestAborted);
    }
}
