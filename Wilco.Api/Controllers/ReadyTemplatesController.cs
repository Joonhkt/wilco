using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Prepare a ready-to-use template" wizard: choices, checks and plan, job launch. Rights of "New VM…",
///     checked on the whole datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/ready-templates")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.CreateVm)]
[Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
public sealed class ReadyTemplatesController(IReadyTemplateService templates, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Official images, VMs, Windows ISOs, nodes, storages, free number.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices.</response>
    [HttpGet("options")]
    [ProducesResponseType(typeof(ApiResponse<ReadyTemplateOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReadyTemplateOptionsDto>>> OptionsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ReadyTemplateOptionsDto>.Ok(await templates.GetOptionsAsync(datacenterId, ct)));

    /// <summary>Checks and steps of a request, without writing anything.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Source, node, storage, number and name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Checks and steps.</response>
    [HttpPost("review")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ReadyTemplateReviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReadyTemplateReviewDto>>> ReviewAsync(string datacenterId, [FromBody] ReadyTemplateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReadyTemplateReviewDto>.Ok(await templates.ReviewAsync(datacenterId, request, ct)));

    /// <summary>Starts the template job (checks read again, arming).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Request; the Windows password is never kept.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Blocking check, number taken, datacenter not armed.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync(string datacenterId, [FromBody] ReadyTemplateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await templates.StartAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Allow snippets" on the storage offered for this node (arming, audit); returns the choices read again.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Node chosen in the wizard.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices read again.</response>
    /// <response code="400">No directory, NFS or CephFS storage to offer on this node.</response>
    /// <response code="403">Without the right to add a storage (UserRoles.AddClusterStorage, checked by the service).</response>
    /// <response code="409">Datacenter not armed.</response>
    [HttpPost("allow-snippets")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ReadyTemplateOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReadyTemplateOptionsDto>>> AllowSnippetsAsync(string datacenterId, [FromBody] ReadySnippetsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReadyTemplateOptionsDto>.Ok(await templates.AllowSnippetsAsync(datacenterId, request.Node, users.Current, ct)));

    /// <summary>"Undo": deletes the copy made by the wizard (name typed again), stopped first.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Number of the copy and its name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Not a copy from the wizard, or different name.</response>
    [HttpPost("undo")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DeleteVm)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> UndoAsync(string datacenterId, [FromBody] ReadyTemplateUndoRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await templates.UndoAsync(datacenterId, request, users.Current, ct)));
}
