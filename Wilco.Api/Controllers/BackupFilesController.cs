using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Files of a PBS backup of a VM (page › Backups › Browse the files): with the "VM backups" function
///     on the VM, like Restore. Browsing and downloading write nothing (without arming, the download is recorded under a number; it is signed
///     on a production armed by passkey);
///     restoring a file into the VM goes through the guest agent, under the arming veto.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/backup-files")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.BackupVm)]
[Function(Capabilities.VmBackups, Check = FunctionCheck.Guest)]
public sealed class BackupFilesController(IBackupFilesService files, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Response header of a download: the number of the operation (the interface shows it and copies it).</summary>
    public const string OperationHeader = "X-Wilco-Operation";

    /// <summary>Content of a folder of the backup (the root: its disks).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="volume">PBS backup of the VM ("pbs:backup/vm/101/2026-10-23T04:22:13Z").</param>
    /// <param name="path">Folder ("/": the root).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Content.</response>
    /// <response code="404">Backup of another VM.</response>
    /// <response code="409">Unreadable (encrypted) partition.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<BackupFileListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupFileListDto>>> ListAsync(string datacenterId, int vmId, [FromQuery] string? volume, [FromQuery] string? path,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupFileListDto>.Ok(await files.ListAsync(datacenterId, vmId, volume, path, ct)));

    /// <summary>Search by name in a folder and its subfolders (adjustable caps).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="volume">PBS backup of the VM.</param>
    /// <param name="path">Starting folder.</param>
    /// <param name="q">Text searched in the names.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Results.</response>
    [HttpGet("search")]
    [ProducesResponseType(typeof(ApiResponse<BackupFileSearchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupFileSearchDto>>> SearchAsync(string datacenterId, int vmId, [FromQuery] string? volume,
        [FromQuery] string? path, [FromQuery] string? q, CancellationToken ct) =>
        Ok(ApiResponse<BackupFileSearchDto>.Ok(await files.SearchAsync(datacenterId, vmId, volume, path, q, ct)));

    /// <summary>Token rights missing to browse the PBS backups of the VM: the greyed-out circle says why (null: nothing is missing).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="storage">PBS storages of the VM's backups.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Missing rights, or null.</response>
    [HttpGet("access")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string?>>> AccessAsync(string datacenterId, int vmId, [FromQuery] string[]? storage, CancellationToken ct) =>
        Ok(ApiResponse<string?>.Ok(await files.TokenRefusalAsync(datacenterId, vmId, storage ?? [], ct)));

    /// <summary>
    ///     Downloads a file as is, a folder as a .zip, or several items as one .zip (a folder goes into it as a .zip): streamed, nothing
    ///     is kept; recorded under a number (<see cref="OperationHeader" /> header).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="volume">PBS backup of the VM.</param>
    /// <param name="path">Chosen items.</param>
    /// <param name="folder">Those that are folders.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The file.</response>
    [HttpGet("download")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task DownloadAsync(string datacenterId, int vmId, [FromQuery] string? volume, [FromQuery] string[]? path, [FromQuery] string[]? folder,
        CancellationToken ct)
    {
        var download = await files.DownloadAsync(datacenterId, vmId, volume, path ?? [], new HashSet<string>(folder ?? [], StringComparer.Ordinal),
            users.Current, ct);
        Response.ContentType = download.ContentType;
        Response.ContentLength = download.Length;
        Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = download.FileName, DispositionType = "attachment" }.ToString();
        Response.Headers.XContentTypeOptions = "nosniff";
        if (download.OperationNumber is { } number)
            Response.Headers[OperationHeader] = number;
        // A .zip of several items is written on the fly: compression closes each entry with a synchronous write.
        if (HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>() is { } body)
            body.AllowSynchronousIO = true;
        await download.WriteAsync(Response.Body, ct);
    }

    /// <summary>
    ///     Challenge to download files of a backup of a production under "Production arming by passkey": the passkey signs these files only.
    ///     Without data: nothing to sign, the download opens.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="request">Backup and files to download.</param>
    /// <param name="passkeys">Passkeys.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Challenge.</response>
    /// <response code="403">No active passkey for this person.</response>
    [NotByToken]
    [HttpPost("passkey/challenge")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto?>>> PasskeyChallengeAsync(string datacenterId, int vmId, [FromBody] BackupFilesPasskeyRequest request,
        [FromServices] IPasskeyService passkeys, CancellationToken ct)
    {
        var (guest, signed) = await files.ToSignAsync(datacenterId, vmId, request, ct);
        return Ok(ApiResponse<PasskeyChallengeDto?>.Ok(await passkeys.FilesChallengeAsync(users.Current, guest, request.Volume!, signed, ct)));
    }

    /// <summary>Answer of the passkey: the signed files open for "Signed consoles and files: duration"; nothing is armed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="request">Answer of the browser.</param>
    /// <param name="passkeys">Passkeys.</param>
    /// <param name="inventory">Inventory.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">End of the signature.</response>
    [NotByToken]
    [HttpPost("passkey")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyOpeningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyOpeningDto>>> PasskeyAsync(string datacenterId, int vmId, [FromBody] PasskeyResponseRequest request,
        [FromServices] IPasskeyService passkeys, [FromServices] IInventoryService inventory, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyOpeningDto>.Ok(await passkeys.OpenAsync(users.Current, await inventory.FindGuestAsync(datacenterId, vmId, ct), true, request, ct)));

    /// <summary>Restores a file of the backup into the VM through the guest agent (60 KB at most); read again and compared.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="request">Backup, file, folder of the VM, "next to it" or "in its place".</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">File written.</response>
    /// <response code="409">Too large, binary, VM stopped, agent absent.</response>
    [HttpPost("restore")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<BackupFileRestoreResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupFileRestoreResult>>> RestoreAsync(string datacenterId, int vmId, [FromBody] BackupFileRestoreRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupFileRestoreResult>.Ok(await files.RestoreAsync(datacenterId, vmId, request, users.Current, ct)));
}
