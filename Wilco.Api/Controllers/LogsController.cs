using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Infrastructure › Logs: nodes, VMs and containers read on demand. Infra admin (nodes included) or whoever
///     runs commands in their VMs (their logs only): the service only reads the sources in scope and validates again each requested
///     source. Pattern alerts are managed with the right of notification rules.
/// </summary>
[ApiController]
[Route("api/logs")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadLogs)]
[Function(Capabilities.VmCommand)]
public sealed class LogsController(ILogsService logs, ILogAlertService alerts, ICurrentUserAccessor users, LoadReportProgressStore progress) : ControllerBase
{
    /// <summary>The sources the person can read.</summary>
    /// <response code="200">Nodes, VMs and containers.</response>
    [HttpGet("sources")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LogSourceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LogSourceDto>>>> SourcesAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LogSourceDto>>.Ok(await logs.SourcesAsync(users.Current, ct)));

    /// <summary>Reads the checked sources over the period: grouped lines, tiles, histogram, Top 5, unreadable sources (read-only).</summary>
    /// <param name="sources">Checked sources; without: all those allowed.</param>
    /// <param name="levels">Levels; without: all.</param>
    /// <param name="hours">Period in hours (bounded by the setting).</param>
    /// <param name="search">Pattern, <c>source:</c>, <c>niveau:</c>, <c>hôte:</c>.</param>
    /// <param name="from">Narrowed start (click on a bar).</param>
    /// <param name="to">Narrowed end.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="nodesOnly">Nodes only (quick reading).</param>
    /// <param name="readId">Reading identifier chosen by the page, to follow the steps (<c>progress</c>); without: no tracking.</param>
    /// <param name="fresh">"Refresh": read everything again, without reusing the recent reading of VMs and containers.</param>
    /// <response code="200">Reading.</response>
    [HttpGet("read")]
    [ProducesResponseType(typeof(ApiResponse<LogsReadDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LogsReadDto>>> ReadAsync([FromQuery] string[]? sources, [FromQuery] LogLineLevel[]? levels, [FromQuery] int hours,
        [FromQuery] string? search, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken ct, [FromQuery] bool nodesOnly = false,
        [FromQuery] [MaxLength(64)] string? readId = null, [FromQuery] bool fresh = false) =>
        Ok(ApiResponse<LogsReadDto>.Ok(await logs.ReadAsync(
            new LogsQuery
            {
                Sources = sources ?? [], Levels = levels ?? [], Hours = hours, Search = search, From = from, To = to, NodesOnly = nodesOnly, ReadId = readId,
                Fresh = fresh
            }, users.Current, ct)));

    /// <summary>Real steps of reading <paramref name="readId" /> (connection, reading of each source, analysis, counting), like those of the Load report. Unknown: <c>known</c> false.</summary>
    /// <param name="readId">Identifier given to the reading.</param>
    /// <response code="200">Steps.</response>
    [HttpGet("progress")]
    [ProducesResponseType(typeof(ApiResponse<LoadReportProgressDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<LoadReportProgressDto>> GetProgress([FromQuery] [MaxLength(64)] string? readId) =>
        Ok(ApiResponse<LoadReportProgressDto>.Ok(progress.Snapshot(readId)));

    /// <summary>"Context" of a line: 20 lines before and after, from the same source (read-only).</summary>
    /// <response code="200">Surrounding lines.</response>
    /// <response code="400">Source unknown or out of scope.</response>
    [HttpGet("context")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LogLineDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LogLineDto>>>> ContextAsync([FromQuery] string source, [FromQuery] DateTimeOffset at,
        [FromQuery] string message, [FromQuery] int hours, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LogLineDto>>.Ok(await logs.ContextAsync(
            new LogContextRequest { SourceId = source ?? "", At = at, Message = message ?? "", Hours = hours }, users.Current, ct)));

    /// <summary>The pattern alerts and their latest triggerings.</summary>
    /// <response code="200">Alerts.</response>
    [HttpGet("alerts")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LogAlertDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LogAlertDto>>>> AlertsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LogAlertDto>>.Ok(await alerts.ListAsync(ct)));
}
