using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Application templates. Managing them (create, modify, delete, upload a file): "Manage app templates" function,
///     never by an API key or MCP. Running them: "Install an app" on the VM, or one's lab environment, and the template
///     open to the person; by a key, the "Applications" right checked on purpose.
/// </summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
public sealed class AppTemplatesController(IAppTemplateService templates, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>All templates, for whoever manages them (never a secret).</summary>
    /// <response code="200">Templates.</response>
    [HttpGet("app-templates")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.ManageAppTemplates)]
    [Function(Capabilities.AppTemplatesManage, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AppTemplateDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AppTemplateDto>>>> ListAsync(CancellationToken ct)
    {
        RefuseToken();
        return Ok(ApiResponse<IReadOnlyList<AppTemplateDto>>.Ok(await templates.ListAsync(ct)));
    }

    /// <summary>New template.</summary>
    /// <response code="200">Template saved (revision 1).</response>
    /// <response code="400">Template refused (key, lines, parameters, source).</response>
    /// <response code="403">Missing right, or call by an API key.</response>
    [HttpPost("app-templates")]
    [Authorize(Roles = UserRoles.ManageAppTemplates)]
    [Function(Capabilities.AppTemplatesManage, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<AppTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppTemplateDto>>> CreateAsync([FromBody] AppTemplateSaveRequest request, CancellationToken ct)
    {
        RefuseToken();
        return Ok(ApiResponse<AppTemplateDto>.Ok(await templates.SaveAsync(null, request, users.Current, ct)));
    }

    /// <summary>Template modified (revision + 1).</summary>
    /// <response code="200">Template saved.</response>
    [HttpPut("app-templates/{id:long}")]
    [Authorize(Roles = UserRoles.ManageAppTemplates)]
    [Function(Capabilities.AppTemplatesManage, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<AppTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppTemplateDto>>> UpdateAsync(long id, [FromBody] AppTemplateSaveRequest request, CancellationToken ct)
    {
        RefuseToken();
        return Ok(ApiResponse<AppTemplateDto>.Ok(await templates.SaveAsync(id, request, users.Current, ct)));
    }

    /// <summary>Template deleted (its file too).</summary>
    /// <response code="200">Deleted.</response>
    [HttpDelete("app-templates/{id:long}")]
    [Authorize(Roles = UserRoles.ManageAppTemplates)]
    [Function(Capabilities.AppTemplatesManage, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(long id, CancellationToken ct)
    {
        RefuseToken();
        await templates.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Template file uploaded to the server (raw body): SHA-256 computed on upload, size bounded by the setting.</summary>
    /// <response code="200">Template with its file.</response>
    /// <response code="400">Missing name, empty or too large file.</response>
    [HttpPost("app-templates/{id:long}/file")]
    [DisableRequestSizeLimit]
    [Authorize(Roles = UserRoles.ManageAppTemplates)]
    [Function(Capabilities.AppTemplatesManage, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<AppTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppTemplateDto>>> UploadAsync(long id, [FromQuery] string? fileName, CancellationToken ct)
    {
        RefuseToken();
        return Ok(ApiResponse<AppTemplateDto>.Ok(await templates.UploadAsync(id, fileName, Request.Body, users.Current, WilcoClaimsTransformation.InputsOf(HttpContext), ct)));
    }

    /// <summary>Templates the caller can run (no lines, no file, no secret).</summary>
    /// <response code="200">Runnable templates.</response>
    [HttpGet("app-templates/launchable")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.InstallApp)]
    [Function(Capabilities.AppInstall)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AppTemplateLaunchDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AppTemplateLaunchDto>>>> LaunchableAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AppTemplateLaunchDto>>.Ok(await templates.LaunchableAsync(users.Current, ct)));

    /// <summary>Templates that can be run on this VM, and its latest installations.</summary>
    /// <response code="200">Choices of the "Install an app" window.</response>
    [HttpGet("app-templates/choices")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.InstallApp)]
    [Function(Capabilities.AppInstall)]
    [ProducesResponseType(typeof(ApiResponse<AppInstallChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppInstallChoicesDto>>> ChoicesAsync([FromQuery] string datacenterId, [FromQuery] int vmId,
        CancellationToken ct) =>
        Ok(ApiResponse<AppInstallChoicesDto>.Ok(await templates.ChoicesAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>
    ///     Under "Production arming by passkey": prepares the installation on the VM of the request (same checks as the run) and returns
    ///     each exact command to sign (secrets and link masked), then the run carries <see cref="AppInstallRequest.PlanId" />.
    /// </summary>
    /// <response code="200">Plan to sign.</response>
    /// <response code="400">Value refused, VM stopped or without agent, Windows, or datacenter that is not armed by passkey.</response>
    /// <response code="403">Template closed to the person, outside its "Where", or missing right on the VM.</response>
    [HttpPost("app-templates/install/plan")]
    [Authorize(Roles = UserRoles.InstallApp)]
    [Function(Capabilities.AppInstall)]
    [ProducesResponseType(typeof(ApiResponse<AppInstallPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppInstallPlanDto>>> PlanAsync([FromBody] AppInstallRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AppInstallPlanDto>.Ok(await templates.PlanAsync(request.DatacenterId, request.VmId, request, users.Current, ct)));

    /// <summary>
    ///     Runs a template on the VM of the request: a job with Checks, Source, Installation, Cleanup. The VM is in the body, not in the
    ///     route: the service judges by itself (its lab environment, or "Install an app" on the VM), like the lab.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Value refused, VM stopped or without agent, Windows.</response>
    /// <response code="403">Template closed to the person, outside its "Where", or missing right on the VM.</response>
    /// <response code="409">Datacenter locked.</response>
    [HttpPost("app-templates/install")]
    [Authorize(Roles = UserRoles.InstallApp)]
    [Function(Capabilities.AppInstall)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> InstallAsync([FromBody] AppInstallRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await templates.InstallAsync(request.DatacenterId, request.VmId, request, users.Current, ct)));

    /// <summary>Managing templates runs root in the VMs: never by an API key, whatever its rights.</summary>
    private void RefuseToken()
    {
        if (PersonalTokenAuthenticationHandler.IsTokenRequest(HttpContext))
            throw ApiException.Forbidden(Messages.AppTemplate_ViaToken);
    }
}
