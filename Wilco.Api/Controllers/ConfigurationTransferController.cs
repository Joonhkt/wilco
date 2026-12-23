using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Administration › Export / Import, administrator only: export of parts of the configuration (secrets excluded or
///     encrypted with an export password, never in clear text), check of a file (nothing is written), then import of the chosen parts.
/// </summary>
[ApiController]
[Route("api/configuration")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.TransferConfiguration)]
[Function(Capabilities.ConfigurationTransfer)]
public sealed class ConfigurationTransferController(IConfigurationTransferService transfer, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Number of rows in each part.</summary>
    /// <response code="200">Parts and counts.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationSummaryDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<ConfigurationSummaryDto>.Ok(await transfer.SummaryAsync(ct)));

    /// <summary>Exports the checked parts: a .zip file (base 64), audited.</summary>
    /// <response code="200">The file.</response>
    /// <response code="400">No part, or export password too short.</response>
    /// <response code="403">Secrets or database requested by an API token.</response>
    [HttpPost("export")]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationExportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationExportDto>>> ExportAsync([FromBody] ConfigurationExportRequest request, CancellationToken ct)
    {
        // Secrets encrypted with a password chosen by the caller (Proxmox tokens, node SSH keys, passwords) or full database: never by
        // an API token, which would extract them all in a single call; without the secrets, export remains open to it.
        if ((request.Secrets == ConfigurationSecrets.Encrypted || request.Database) && PersonalTokenAuthenticationHandler.IsTokenRequest(HttpContext))
            throw ApiException.Forbidden(Messages.Error_ApiToken_NoSecretExport);
        return Ok(ApiResponse<ConfigurationExportDto>.Ok(await transfer.ExportAsync(request, users.Current, ct)));
    }

    /// <summary>Checks a file part by part: added, replaced, unchanged, removed, ignored. Nothing is written.</summary>
    /// <response code="200">The report.</response>
    /// <response code="400">Unreadable or too large file, or wrong export password.</response>
    [HttpPost("verifier")]
    [ImportSizeLimit]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationImportReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationImportReportDto>>> VerifyAsync([FromBody] ConfigurationImportRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ConfigurationImportReportDto>.Ok(await transfer.ImportAsync(request, apply: false, users.Current, ct)));

    /// <summary>Imports the chosen parts (merge or replace), in a single transaction; audited.</summary>
    /// <response code="200">The import report.</response>
    /// <response code="400">File refused (unreadable, newer, wrong password).</response>
    [HttpPost("importer")]
    [ImportSizeLimit]
    // An import file carries accounts, their passwords and their roles: never by an API token ("Close everything").
    [NotByToken(nameof(Messages.Error_ApiToken_NoImport))]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationImportReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationImportReportDto>>> ImportAsync([FromBody] ConfigurationImportRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ConfigurationImportReportDto>.Ok(await transfer.ImportAsync(request, apply: true, users.Current, ct)));

    /// <summary>The demo package can be loaded (demo image, database without datacenter).</summary>
    /// <response code="200">Available or not.</response>
    [HttpGet("demo")]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationDemoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationDemoDto>>> DemoAsync(CancellationToken ct) =>
        Ok(ApiResponse<ConfigurationDemoDto>.Ok(await transfer.DemoAsync(ct)));

    /// <summary>Loads the demo package (merge of the parts, without arming); audited.</summary>
    /// <response code="200">The import report.</response>
    /// <response code="409">Not in demo mode, or database already filled.</response>
    [HttpPost("demo")]
    [ProducesResponseType(typeof(ApiResponse<ConfigurationImportReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConfigurationImportReportDto>>> LoadDemoAsync(CancellationToken ct) =>
        Ok(ApiResponse<ConfigurationImportReportDto>.Ok(await transfer.LoadDemoAsync(users.Current, ct)));
}

/// <summary>
///     Body size of an import (file in base 64 inside the JSON) aligned with the setting "Maximum size of an imported configuration
///     file", instead of Kestrel's fixed limit (30 MB): set before the body is read; the service checks the file size again.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ImportSizeLimitAttribute : Attribute, IResourceFilter
{
    private const long Megabyte = 1024 * 1024;

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is null || feature.IsReadOnly)
            return;
        var settings = context.HttpContext.RequestServices.GetRequiredService<ISettingsService>();
        // Base 64: 4 bytes for 3; 1 MB of margin for the rest of the JSON (password, chosen parts, code).
        feature.MaxRequestBodySize = settings.GetInteger(ConfigurationTransferSettings.ImportMaxMegabytes) * Megabyte / 3 * 4 + Megabyte;
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
