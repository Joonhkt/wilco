using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Loki (optional): password or token stored in the vault (never sent back, never logged), and connection test. The address and
///     the other settings are catalog parameters (Settings › Operations).
/// </summary>
[ApiController]
[Route("api/logs/loki")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class LokiController(ILokiCredentialStore credential, ILokiClient loki, IAuditService audit, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Is Loki configured, is its secret in the vault? (never the secret).</summary>
    /// <response code="200">State.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<LokiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LokiStatusDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<LokiStatusDto>.Ok(await StatusAsync(null, ct)));

    /// <summary>Stores the password or token in the vault; audited without the secret.</summary>
    /// <response code="200">State.</response>
    /// <response code="400">Secret empty, too long or containing spaces.</response>
    [HttpPut("secret")]
    [ProducesResponseType(typeof(ApiResponse<LokiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LokiStatusDto>>> SetSecretAsync([FromBody] LokiSecretRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await SetSecretCoreAsync(credential, audit, users.Current, request.Secret, ct);
        return Ok(ApiResponse<LokiStatusDto>.Ok(await StatusAsync(null, ct)));
    }

    /// <summary>Removes the secret from the vault; audited.</summary>
    /// <response code="200">State.</response>
    [HttpDelete("secret")]
    [ProducesResponseType(typeof(ApiResponse<LokiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LokiStatusDto>>> DeleteSecretAsync(CancellationToken ct)
    {
        await credential.DeleteAsync(users.Current, ct);
        await LogAsync(audit, users.Current, nameof(Entities.Resources.Messages.AuditText_Loki_SecretRemoved));
        return Ok(ApiResponse<LokiStatusDto>.Ok(await StatusAsync(null, ct)));
    }

    /// <summary>Test the connection: reads Loki's labels with the settings in use (read-only).</summary>
    /// <response code="200">State, with the reason if Loki does not respond.</response>
    [HttpPost("test")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<LokiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LokiStatusDto>>> TestAsync(CancellationToken ct) =>
        Ok(ApiResponse<LokiStatusDto>.Ok(await TestCoreAsync(loki, credential, ct)));

    private Task<LokiStatusDto> StatusAsync(string? test, CancellationToken ct) => StatusOfAsync(loki, credential, test, ct);

    /// <summary>Secret checked (no space, 2 000 characters at most), stored in the vault, audited without it: the screen and the MCP tool set_loki_secret.</summary>
    internal static async Task SetSecretCoreAsync(ILokiCredentialStore credential, IAuditService audit, AppUser user, string raw, CancellationToken ct)
    {
        var value = (raw ?? "").Trim();
        if (value.Length is 0 or > 2000 || value.Any(char.IsWhiteSpace))
            throw ApiException.Validation(Entities.Resources.Messages.Loki_SecretInvalid);
        await credential.SetAsync(value, user, ct);
        await LogAsync(audit, user, nameof(Entities.Resources.Messages.AuditText_Loki_SecretSet));
    }

    /// <summary>Connection test with the settings in use: the screen and the MCP tool test_loki.</summary>
    internal static async Task<LokiStatusDto> TestCoreAsync(ILokiClient loki, ILokiCredentialStore credential, CancellationToken ct) =>
        await StatusOfAsync(loki, credential, loki.IsConfigured ? await loki.TestAsync(ct) ?? "" : Entities.Resources.Messages.Loki_NotConfigured, ct);

    /// <summary>State of Loki (never the secret): the screen and the MCP tools.</summary>
    internal static async Task<LokiStatusDto> StatusOfAsync(ILokiClient loki, ILokiCredentialStore credential, string? test, CancellationToken ct) =>
        new() { Configured = loki.IsConfigured, HasSecret = await credential.HasAsync(ct), TestError = string.IsNullOrEmpty(test) ? null : test };

    private static Task LogAsync(IAuditService audit, AppUser user, string what) =>
        audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, SecretsIntegrations.LokiRow,
            new AuditContext { EntityName = "Identifiant de Loki", Detail = AuditDetail.Of(what) });
}
