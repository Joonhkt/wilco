using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>"Silence notifications" of a datacenter (datacenter page): mail, Teams and webhooks skipped until the silence ends.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/notifications-silence")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NotificationSilenceController(INotificationSilenceService silences, ICurrentUserAccessor users, IArmingService arming, IInventoryService inventory)
    : ControllerBase
{
    /// <summary>Current silence (end, author), or none.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Silence.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NotificationSilenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationSilenceDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NotificationSilenceDto>.Ok(await silences.GetAsync(datacenterId, ct)));

    /// <summary>Silences the datacenter's notifications for 1 h, 4 h or until the next 8 o'clock in the morning (at most the duration set in
    /// Settings). Audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Chosen duration.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Silence set.</response>
    /// <response code="403">API key, and the production datacenter is not armed for it.</response>
    [HttpPut]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationSilenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationSilenceDto>>> SetAsync(string datacenterId, [FromBody] NotificationSilenceRequest request, CancellationToken ct)
    {
        arming.RequireForKey(users.Current, await inventory.GetDatacenterAsync(datacenterId, ct));
        return Ok(ApiResponse<NotificationSilenceDto>.Ok(await silences.SetAsync(datacenterId, request, users.Current, ct)));
    }

    /// <summary>Restores the datacenter's notifications. Audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Notifications restored.</response>
    [HttpDelete]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationSilenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationSilenceDto>>> ClearAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NotificationSilenceDto>.Ok(await silences.ClearAsync(datacenterId, users.Current, ct)));
}
