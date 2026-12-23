using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     VM services (Services page, inventory column): listening ports of each running VM, according to the last reading done in the
///     background. Read-only: no reading at call time.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class ServicesController(IGuestServicesService services, IServicesDetectionService detection, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Services of the visible VMs of all datacenters; new and gone over the from-to period (without bounds: the "Services:
    ///     new or gone" delay up to now; 366 days back at most).
    /// </summary>
    /// <response code="200">One block per datacenter.</response>
    /// <response code="400">Period reversed or out of range.</response>
    [HttpGet("api/services")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterServicesDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterServicesDto>>>> GetAllAsync([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterServicesDto>>.Ok(await services.GetAllAsync(from, to, ct)));

    /// <summary>Background reading in progress: VMs read out of the total (bar of the Services page).</summary>
    /// <response code="200">Progress.</response>
    [HttpGet("api/services/progress")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<ServicesProgressDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<ServicesProgressDto>> GetProgress() => Ok(ApiResponse<ServicesProgressDto>.Ok(services.Progress));

    /// <summary>
    ///     "Run the detection": starts reading all the VMs right away, in the background (same pass as the 24 h one); a job followed in Tasks,
    ///     audited, and the progress bar of the Services page. Read-only: nothing is changed in the VMs.
    /// </summary>
    /// <response code="200">Detection started: job number.</response>
    /// <response code="409">A reading of the VMs is already running.</response>
    [HttpPost("api/services/detect")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<ServicesDetectStartDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<ServicesDetectStartDto>>> DetectAsync(CancellationToken ct) =>
        Ok(ApiResponse<ServicesDetectStartDto>.Ok(await detection.StartAsync(users.Current, ct)));

    /// <summary>Services of the visible VMs of a datacenter.</summary>
    /// <response code="200">Services per VM (empty until the background reading has run).</response>
    [HttpGet("api/datacenters/{datacenterId}/services")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "datacenterId")]
    [ProducesResponseType(typeof(ApiResponse<DatacenterServicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterServicesDto>>> GetDatacenterAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterServicesDto>.Ok(await services.GetDatacenterAsync(datacenterId, ct)));
}

/// <summary>Services of a VM (VM page): last reading, or immediate reading (Refresh).</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/services")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
public sealed class GuestServicesController(IGuestServicesService services) : ControllerBase
{
    /// <summary>Services of the VM according to the last reading; null if it has not been read yet.</summary>
    /// <response code="200">Services, or null.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<GuestServicesDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<GuestServicesDto?>> Get(string datacenterId, int vmId) =>
        Ok(ApiResponse<GuestServicesDto?>.Ok(services.GetGuest(datacenterId, vmId)));

    /// <summary>Reads the VM right away (through its node); changes nothing.</summary>
    /// <response code="200">Services read, or the reason for a failure.</response>
    /// <response code="400">Reading turned off for this datacenter.</response>
    [HttpPost("refresh")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<GuestServicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestServicesDto>>> RefreshAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestServicesDto>.Ok(await services.RefreshGuestAsync(datacenterId, vmId, ct)));
}

/// <summary>Links between services (Links view, VM page): seen in the VMs, in Docker and by the firewalls. Read-only.</summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class LinksController(IGuestLinksService links) : ControllerBase
{
    /// <summary>Links where each VM is visible, and their sources.</summary>
    /// <response code="200">Links seen within the forget delay of Settings.</response>
    [HttpGet("api/service-links")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<LinksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinksDto>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<LinksDto>.Ok(await links.GetAllAsync(ct)));

    /// <summary>Links of a VM (incoming and outgoing).</summary>
    /// <response code="200">Links of the VM.</response>
    [HttpGet("api/datacenters/{datacenterId}/guests/{vmId:int}/service-links")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<LinksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinksDto>>> GetGuestAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<LinksDto>.Ok(await links.GetGuestAsync(datacenterId, vmId, ct)));
}
