using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     An operation by its number ("/operations/26A-42" page): the full number or its short form (unique across all of {app}: the counter
///     is monthly and global). Only shows what the caller already sees elsewhere: audit entries with "Audit log", those of a
///     datacenter they read entirely or that they started themselves; the job that carried it out with the same rules as Tasks. An unknown number and
///     a non-visible number get the same response (404, same text): nothing is revealed.
/// </summary>
[ApiController]
[Route("api/operations")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class OperationsController(IAuditRepository audits, IJobRepository jobs, IInfraScope scope, IAccessContext access, IMaintenanceViews views) : ControllerBase
{
    /// <summary>An operation by its number (full or short, any case and dash optional).</summary>
    /// <param name="number">"11131.26A-42" or "26A-42".</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The operation.</response>
    /// <response code="404">Unknown, or not visible (same response).</response>
    [HttpGet("{number}")]
    [ProducesResponseType(typeof(ApiResponse<OperationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationDto>>> GetAsync(string number, CancellationToken ct)
    {
        var seesAudit = UserRoles.AnyOf(User, UserRoles.ReadAudit);
        var operation = await OperationReader.ReadAsync(number, seesAudit, access.Scope(Capabilities.AuditRead), audits, jobs, scope, views, ct);
        return Ok(ApiResponse<OperationDto>.Ok(operation));
    }
}
