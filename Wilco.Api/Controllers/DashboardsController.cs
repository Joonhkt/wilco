using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Editable dashboards: each person's layout (widgets, order, sizes, settings) and the default layout of each
///     role. Widget data comes from the usual API endpoints (dashboard, health, Ceph, steering…), each with its own rights.
/// </summary>
[ApiController]
[Route("api/dashboards/{board}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
// Role sets per action: one's own layout (read the dashboard) and the role defaults ("Change settings").
[Authorize]
public sealed class DashboardsController(IDashboardLayoutService layouts, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Layout shown to the caller (in "view as": that of the viewed person): their own, otherwise that of their role, otherwise the one
    ///     shipped with the application. Widgets they are not allowed to see are removed from it (<c>Hidden</c> counts them).
    /// </summary>
    /// <param name="board">Dashboard ("home": the home page).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Layout.</response>
    /// <response code="404">Unknown dashboard.</response>
    [HttpGet("layout")]
    [AnyAuthenticated]
    [Authorize(Roles = UserRoles.ReadDashboard)]
    [ProducesResponseType(typeof(ApiResponse<DashboardLayoutDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardLayoutDto>>> GetAsync(string board, CancellationToken ct) =>
        Ok(ApiResponse<DashboardLayoutDto>.Ok(await layouts.GetAsync(board, Viewer(), ct)));

    /// <summary>Saves the caller's layout (validated: known types, allowed sizes, settings, number of widgets).</summary>
    /// <param name="board">Dashboard.</param>
    /// <param name="request">Widgets in display order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Saved layout, as it is now displayed.</response>
    /// <response code="400">Invalid layout.</response>
    /// <response code="403">A widget requires a right the caller does not have, or "view as" (read-only).</response>
    [HttpPut("layout")]
    [AnyAuthenticated]
    [Authorize(Roles = UserRoles.ReadDashboard)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DashboardLayoutDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardLayoutDto>>> SaveAsync(string board, [FromBody] DashboardLayoutRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DashboardLayoutDto>.Ok(await layouts.SaveAsync(board, request, Viewer(), users.Current, ct)));

    /// <summary>Forgets the caller's layout: that of their role applies again.</summary>
    /// <param name="board">Dashboard.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Default layout, now displayed.</response>
    [HttpDelete("layout")]
    [AnyAuthenticated]
    [Authorize(Roles = UserRoles.ReadDashboard)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DashboardLayoutDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardLayoutDto>>> ResetAsync(string board, CancellationToken ct) =>
        Ok(ApiResponse<DashboardLayoutDto>.Ok(await layouts.ResetAsync(board, Viewer(), ct)));

    /// <summary>Default layout of each role (Infra admin, Proxmox, Support, Management): saved by an admin, or shipped.</summary>
    /// <param name="board">Dashboard.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One entry per role.</response>
    [HttpGet("defaults")]
    [Function(Capabilities.SettingsManage)]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DashboardDefaultDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DashboardDefaultDto>>>> GetDefaultsAsync(string board, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DashboardDefaultDto>>.Ok(await layouts.GetDefaultsAsync(board, ct)));

    /// <summary>
    ///     Saves the default layout of a role (audited). Widgets this role cannot see are removed from it
    ///     (<c>Dropped</c> counts them): an admin can start from their own.
    /// </summary>
    /// <param name="board">Dashboard.</param>
    /// <param name="role">Role: DevOps (Infra admin, IT included), Proxmox, Support or Wilco.Pilotage (Management).</param>
    /// <param name="request">Widgets in display order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Default layout saved.</response>
    /// <response code="400">Unknown role or invalid layout.</response>
    [HttpPut("defaults/{role}")]
    [Function(Capabilities.SettingsManage)]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DashboardDefaultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardDefaultDto>>> SaveDefaultAsync(string board, string role, [FromBody] DashboardLayoutRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<DashboardDefaultDto>.Ok(await layouts.SaveDefaultAsync(board, role, request, users.Current, ct)));

    /// <summary>Goes back to the layout shipped with the application for this role (audited).</summary>
    /// <param name="board">Dashboard.</param>
    /// <param name="role">Role.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Shipped layout.</response>
    [HttpDelete("defaults/{role}")]
    [Function(Capabilities.SettingsManage)]
    [Authorize(Roles = UserRoles.ManageDashboards)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DashboardDefaultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardDefaultDto>>> ResetDefaultAsync(string board, string role, CancellationToken ct) =>
        Ok(ApiResponse<DashboardDefaultDto>.Ok(await layouts.ResetDefaultAsync(board, role, users.Current, ct)));

    /// <summary>The person whose dashboard is read: in "view as", the viewed person (their roles are already those of the request).</summary>
    private DashboardViewer Viewer() =>
        new(HttpContext.Items[WilcoClaimsTransformation.ViewAsItem] as string ?? users.Current.Id, User.IsInRole);
}
