using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Cloud-init templates of a datacenter (ISOs and images › Templates): one slot per followed image (number, state), and "Create" or
///     "Refresh" a slot (job, through the arming veto). The list is read like the ISOs; acting requires the rights of "New VM…",
///     checked on the whole datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/cloud-models")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CloudModelsController(ICloudModelService models, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Slots of the datacenter: followed images, number and state of their template, automatic refresh.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Column of the datacenter.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CloudModelColumnDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudModelColumnDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CloudModelColumnDto>.Ok(await models.GetColumnAsync(datacenterId, ct)));

    /// <summary>Creates the missing template or refreshes the outdated one: image downloaded, template recreated under the same number (job).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="image">Followed image ("debian-12").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Template already up to date, number taken, no node or storage, datacenter not armed.</response>
    [HttpPost("{image}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync(string datacenterId, string image, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await models.StartAsync(datacenterId, image, users.Current, ct)));
}

/// <summary>
///     Latest image of each followed image on the nodes of all datacenters (Settings › Cloud-init templates, "Latest
///     image" column): read-only, for whoever manages the settings.
/// </summary>
[ApiController]
[Route("api/cloud-models/latest")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class CloudModelsLatestController(ICloudModelService models) : ControllerBase
{
    /// <summary>Per followed image: date and version of the most recent image of the templates, datacenters that have it.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One line per followed image.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CloudImageLatestDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CloudImageLatestDto>>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CloudImageLatestDto>>.Ok(await models.LatestAsync(ct)));
}
