using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Cloud-init templates of a datacenter (ISOs and images page): list and checks, "Prepare a template…" from an official image
///     (job), "Complete" a template. The list is read like the ISOs; the rest requires the rights of "New VM…", checked on the
///     whole datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/cloud-templates")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CloudTemplatesController(ICloudTemplateService templates, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>QEMU templates of the datacenter and their checks (cloud-init drive, QEMU agent, serial console).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Templates, the ready ones first.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CloudTemplateDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CloudTemplateDto>>>> ListAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CloudTemplateDto>>.Ok(await templates.ListAsync(datacenterId, ct)));

    /// <summary>Choices of "Prepare a template…": official images, nodes, storages, free number.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices.</response>
    [HttpGet("options")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CloudTemplateOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudTemplateOptionsDto>>> OptionsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CloudTemplateOptionsDto>.Ok(await templates.GetOptionsAsync(datacenterId, ct)));

    /// <summary>Prepares a template: download of the image, creation of the VM, conversion into a template (job).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Image, node, storage, number and name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Number taken, node unavailable, no "import" storage, datacenter not armed.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> PrepareAsync(string datacenterId, [FromBody] CloudTemplateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await templates.PrepareAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Completes a template: cloud-init drive, QEMU agent, serial console (Linux).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">Template number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Configuration written.</response>
    [HttpPost("{vmId:int}/fix")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> FixAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await templates.FixAsync(datacenterId, vmId, users.Current, ct)));
}
