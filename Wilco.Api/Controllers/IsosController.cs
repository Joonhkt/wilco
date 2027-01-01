using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "ISO" page of a datacenter: list of images, upload from the workstation (streamed to Proxmox), download by Proxmox,
///     deletion. Writes require the "Create VMs" function on the datacenter and an armed datacenter (production); ejecting
///     from a drive requires "Configuration", as on the VM page.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/isos")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class IsosController(IIsoService isos, IIsoEjectService ejects, IIsoMoveService moves, ICurrentUserAccessor users, IAccessResolver access) : ControllerBase
{
    /// <summary>Right of this request computed again now, with its own inputs (an upload can last hours).</summary>
    private async Task<bool> StillAllowedAsync(string datacenterId, CancellationToken ct)
    {
        if (WilcoClaimsTransformation.InputsOf(HttpContext) is not { } inputs)
            return true;
        var rights = await access.ResolveAsync(inputs, ct);
        return rights.Active && AccessRules.Allows(rights.Grants, Capabilities.VmCreate, ScopeType.Datacenter, datacenterId, datacenterId);
    }

    /// <summary>Upload storage and all the ISOs of the datacenter.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="fresh">True: storage content read again; false (page opening): reused if recent (setting).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">ISOs.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IsoLibraryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IsoLibraryDto>>> GetAsync(string datacenterId, [FromQuery] bool fresh, CancellationToken ct) =>
        Ok(ApiResponse<IsoLibraryDto>.Ok(await isos.GetLibraryAsync(datacenterId, ct, kept: !fresh)));

    /// <summary>Checks an upload before sending the file: name, size, space, token right (nothing is written).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="fileName">File name (.iso or .img).</param>
    /// <param name="length">File size, in bytes.</param>
    /// <param name="node">Node, for a storage local to each one.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The upload can start (target storage).</response>
    /// <response code="400">Invalid name, file too large, not enough space.</response>
    /// <response code="409">The token does not have the right to write ISOs on this storage.</response>
    [HttpPost("upload/check")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string>>> CheckUploadAsync(string datacenterId, [FromQuery] string fileName, [FromQuery] long length,
        [FromQuery] string? node, CancellationToken ct) =>
        Ok(ApiResponse<string>.Ok(await isos.CheckUploadAsync(datacenterId, fileName, node, length, ct)));

    /// <summary>Uploads an ISO: the body is the file itself (application/octet-stream), streamed through to Proxmox.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="fileName">File name (.iso or .img).</param>
    /// <param name="node">Node, for a storage local to each one.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Uploaded (Proxmox task followed).</response>
    /// <response code="400">Invalid name, file too large, no storage.</response>
    /// <response code="409">An ISO with this name already exists, datacenter locked.</response>
    [HttpPost("upload")]
    [EnableRateLimiting("strict")]
    [DisableRequestSizeLimit]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UploadAsync(string datacenterId, [FromQuery] string fileName, [FromQuery] string? node,
        CancellationToken ct)
    {
        var length = Request.ContentLength ?? throw ApiException.Validation(Entities.Resources.Messages.Iso_LengthRequired);
        await using var body = new RecheckedUploadStream(Request.Body, length, token => StillAllowedAsync(datacenterId, token));
        try
        {
            return Ok(ApiResponse<OperationResult>.Ok(await isos.UploadAsync(datacenterId, fileName, node, body, length, users.Current, ct)));
        }
        catch (Exception) when (body.Refused)
        {
            throw ApiException.Forbidden(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Iso_UploadRightLost, fileName));
        }
    }

    /// <summary>Has Proxmox download an ISO from an http(s) address.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Address, file name, node (local storage).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Download started (Proxmox task followed).</response>
    [HttpPost("download")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DownloadAsync(string datacenterId, [FromBody] IsoDownloadRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await isos.DownloadAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Ejects an ISO from all VMs that have it in a drive, or all ISOs from all VMs (no volume): one job, one step per VM.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Volume ("local:iso/debian.iso"), or nothing to eject everything.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">No CD to eject.</response>
    /// <response code="403">None of these VMs in the person's "Configuration" scope.</response>
    [HttpPost("eject")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.InDatacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> EjectAsync(string datacenterId, [FromBody] IsoEjectRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await ejects.EjectAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Renames an ISO: "mv" through the maintenance SSH key on each node that holds a copy; refused if in a drive or
    ///     if the name exists; a partial failure is reported node by node (retry with "node").
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Volume, new name (with the extension), node of a single copy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Renamed (at least one copy), one line per copy.</response>
    /// <response code="400">Invalid or unchanged name.</response>
    /// <response code="404">ISO not found.</response>
    /// <response code="409">Name already taken, ISO in a drive, or no copy renamed.</response>
    [HttpPost("rename")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<IsoRenameResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IsoRenameResultDto>>> RenameAsync(string datacenterId, [FromBody] IsoRenameRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IsoRenameResultDto>.Ok(await isos.RenameAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Moves or copies ISOs to another storage: one job, one step per ISO (smallest first). Copy verified (size,
    ///     sha256) by the SSH key's "iso-move"; in "Move", CD drives emptied then original removed through the API, only after the
    ///     verification. Name taken on the target: ignored; ISO only on another node: downloaded again if its original address was kept.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">ISOs (volume and node), target storage (and its node if it is local), Copy or Move, name typed again for "all".</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Nothing to move, invalid target, not enough space or target name not typed again.</response>
    /// <response code="403">A VM holding the ISO is outside the "Configuration" scope.</response>
    /// <response code="404">ISO not found.</response>
    /// <response code="409">A move is already running on one of these nodes.</response>
    [HttpPost("move")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> MoveAsync(string datacenterId, [FromBody] IsoMoveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await moves.MoveAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Deletes an ISO.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="volId">Volume ("local:iso/debian.iso").</param>
    /// <param name="node">Node holding it (local storage).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deleted.</response>
    /// <response code="404">ISO not found.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteAsync(string datacenterId, [FromQuery] string volId, [FromQuery] string? node,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await isos.DeleteAsync(datacenterId, volId, node, users.Current, ct)));
}
