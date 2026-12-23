using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Journaux;

namespace Wilco.Api.Controllers;

/// <summary>Pattern alerts of the Logs: same right as notification rules; rule stored in the application, audited.</summary>
[ApiController]
[Route("api/logs/alerts")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class LogAlertsController(ILogsService logs, ILogAlertService alerts, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>How many times the alert would have warned over the default period (read-only).</summary>
    /// <response code="200">Preview, or what is wrong.</response>
    [HttpPost("preview")]
    [ProducesResponseType(typeof(ApiResponse<LogAlertPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LogAlertPreviewDto>>> PreviewAsync([FromBody] LogAlertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LogAlertPreviewDto>.Ok(await logs.PreviewAsync(request, users.Current, ct)));

    /// <summary>Creates a pattern alert (audited, 9671).</summary>
    /// <response code="200">Alert created.</response>
    /// <response code="400">Pattern, threshold, window or sources refused.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<LogAlertDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LogAlertDto>>> CreateAsync([FromBody] LogAlertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LogAlertDto>.Ok(await alerts.CreateAsync(request, users.Current, ct)));

    /// <summary>Changes, pauses or resumes an alert (9675, 9677, 9678).</summary>
    /// <response code="200">Alert up to date.</response>
    /// <response code="400">Pattern, threshold, window or sources refused.</response>
    /// <response code="404">Unknown alert.</response>
    [HttpPut("{number:int}")]
    [ProducesResponseType(typeof(ApiResponse<LogAlertDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LogAlertDto>>> UpdateAsync(int number, [FromBody] LogAlertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LogAlertDto>.Ok(await alerts.UpdateAsync(number, request, users.Current, ct)));

    /// <summary>Removes an alert and its triggerings (9673).</summary>
    /// <response code="200">Alert removed.</response>
    /// <response code="404">Unknown alert.</response>
    [HttpDelete("{number:int}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(int number, CancellationToken ct)
    {
        await alerts.DeleteAsync(number, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
