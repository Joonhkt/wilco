using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Wall screens: the main wall (address /wall, cannot be deleted) and the others (/wall/&lt;nom&gt;). Read: whoever sees the wall
///     (like /api/dashboard); create, save, delete, duplicate: whoever sets up the dashboards ("Set up settings").
/// </summary>
[ApiController]
[Route("api/walls")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
public sealed class WallsController(IWallService walls, IWallLinkService links, IWallExtrasService extras, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Measurements of a wall read apart from the dashboard: one-hour curves of the nodes, VM disks, gone services (caller's scope).</summary>
    /// <param name="windows">Long periods of the Graphs, separated by commas ("day", "week"); empty: the hour only.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Measurements.</response>
    [HttpGet("~/api/wall-extras")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<WallExtras>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallExtras>>> GetExtrasAsync([FromQuery] string? windows, CancellationToken ct) =>
        Ok(ApiResponse<WallExtras>.Ok(await extras.GetForCallerAsync((windows ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), ct)));

    /// <summary>All the walls, the main one first.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Walls.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<WallDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<WallDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<WallDto>>.Ok(await walls.ListAsync(ct)));

    /// <summary>A wall by its name ("principal": the main wall).</summary>
    /// <param name="name">Name of the wall.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Wall.</response>
    /// <response code="404">Wall not found.</response>
    [HttpGet("{name}")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<WallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallDto>>> GetAsync(string name, CancellationToken ct) =>
        Ok(ApiResponse<WallDto>.Ok(await walls.GetAsync(name, ct)));

    /// <summary>Creates a wall.</summary>
    /// <param name="request">Name, title, refresh, forced dark theme, blocks.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Wall created.</response>
    /// <response code="400">Invalid wall.</response>
    /// <response code="409">Name already taken.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<WallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallDto>>> CreateAsync([FromBody] WallSaveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<WallDto>.Ok(await walls.CreateAsync(request, users.Current, ct)));

    /// <summary>Saves a wall, renaming included (the main one keeps its name).</summary>
    /// <param name="name">Current name of the wall.</param>
    /// <param name="request">Wall as it must be displayed.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Wall saved.</response>
    /// <response code="400">Invalid wall.</response>
    /// <response code="404">Wall not found.</response>
    /// <response code="409">New name already taken.</response>
    [HttpPut("{name}")]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<WallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallDto>>> SaveAsync(string name, [FromBody] WallSaveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<WallDto>.Ok(await walls.SaveAsync(name, request, users.Current, ct)));

    /// <summary>Deletes a wall (never the main one).</summary>
    /// <param name="name">Name of the wall.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Wall deleted.</response>
    /// <response code="404">Wall not found.</response>
    /// <response code="409">It is the main wall.</response>
    [HttpDelete("{name}")]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string name, CancellationToken ct)
    {
        await walls.DeleteAsync(name, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Copies a wall under the first free name "&lt;nom&gt;-copie", "-copie-2"… (limited account: "-copie-&lt;marque&gt;" at random).</summary>
    /// <param name="name">Name of the copied wall.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Copy created.</response>
    /// <response code="404">Wall not found.</response>
    [HttpPost("{name}/duplicate")]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<WallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallDto>>> DuplicateAsync(string name, CancellationToken ct) =>
        Ok(ApiResponse<WallDto>.Ok(await walls.DuplicateAsync(name, users.Current, ct)));

    /// <summary>Active display links of a wall (without the token: only its beginning).</summary>
    /// <param name="name">Name of the wall.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Links.</response>
    /// <response code="404">Wall not found.</response>
    [HttpGet("{name}/links")]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<WallLinkDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<WallLinkDto>>>> ListLinksAsync(string name, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<WallLinkDto>>.Ok(await links.ListAsync(name, ct)));

    /// <summary>Number of active display links per wall number.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Numbers.</response>
    [HttpGet("~/api/wall-links/counts")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyDictionary<int, int>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyDictionary<int, int>>>> LinkCountsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyDictionary<int, int>>.Ok(await links.CountsAsync(ct)));

    /// <summary>Creates a display link: the token is only returned here, once. Audited (no. 9471).</summary>
    /// <param name="name">Name of the wall.</param>
    /// <param name="request">Name of the link.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Link created, token included.</response>
    /// <response code="400">Name too long, or no datacenter read entirely.</response>
    /// <response code="404">Wall not found.</response>
    [HttpPost("{name}/links")]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<WallLinkCreatedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WallLinkCreatedDto>>> CreateLinkAsync(string name, [FromBody] WallLinkCreateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<WallLinkCreatedDto>.Ok(await links.CreateAsync(name, request, users.Current, ct)));

    /// <summary>Revokes a display link: the TV is refused as of its next reload. Audited (no. 9473).</summary>
    /// <param name="name">Name of the wall.</param>
    /// <param name="id">Number of the link.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Link revoked.</response>
    /// <response code="404">Wall or link not found, or link already revoked.</response>
    [HttpDelete("{name}/links/{id:long}")]
    [AllowedWithoutAudit]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RevokeLinkAsync(string name, long id, CancellationToken ct)
    {
        await links.RevokeAsync(name, id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
