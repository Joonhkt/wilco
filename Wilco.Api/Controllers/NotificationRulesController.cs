using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Settings › Notifications: where each event goes and its threshold; the configured systems.</summary>
[ApiController]
[Route("api/notification-rules")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class NotificationRulesController(INotificationRulesService rules, INotificationPendingService pending, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>The event catalog, their rules, the configured systems and the default thresholds.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Rules.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NotificationRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationRulesDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationRulesDto>.Ok(await rules.GetAsync(ct)));

    /// <summary>Current events of the engine: since when, and why each one was sent or not. Read-only.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Current events and their reason.</response>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(ApiResponse<NotificationPendingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationPendingDto>>> PendingAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationPendingDto>.Ok(await pending.GetAsync(ct)));

    /// <summary>Saves the rows of the table.</summary>
    /// <param name="update">The rules.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Rules saved.</response>
    /// <response code="400">Unknown event or threshold out of bounds.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationRulesDto>>> SaveAsync([FromBody] NotificationRulesUpdate update, CancellationToken ct) =>
        Ok(ApiResponse<NotificationRulesDto>.Ok(await rules.SaveAsync(update, users.Current, ct)));
}
