using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Metrics page <c>/metrics</c> in Prometheus text format: read with an API token carrying the "Metrics" right (domain
///     <c>metrics</c>), reserved to admins: "Audit log" read function on all (read-only admin; a function
///     that writes is not given to a reading right), the "Metrics" right also opening "See the infrastructure" for the content; metrics
///     limited to what the person holding the key sees. Off by default (Settings › Prometheus): 404 as long as it is.
/// </summary>
[ApiController]
[Route("metrics")]
[EnableRateLimiting("standard")]
[Authorize(Roles = UserRoles.ReadMetrics)]
[Function(Capabilities.AuditRead, Check = FunctionCheck.Everything)]
public sealed class MetricsController(IMetricsService metrics, ISettingsService settings, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Metrics: Health items, failed backups, margin for losing a node, datacenters and connectors.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Text in Prometheus format.</response>
    /// <response code="404">Metrics page turned off.</response>
    [HttpGet]
    [Produces("text/plain")]
    public async Task<IActionResult> GetAsync(CancellationToken ct) =>
        settings.GetBoolean(PrometheusSettings.MetricsEnabled)
            ? Content(await metrics.RenderAsync(users.Current, ct), MetricsExposition.ContentType)
            : NotFound();
}

/// <summary>Prometheus access token entered in Settings: stored in the vault or removed, never sent back.</summary>
[ApiController]
[Route("api/prometheus/key")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class PrometheusKeyController(IPrometheusKeyStore keys, IAuditService audit, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Is a token stored? Never the token itself.</summary>
    /// <response code="200">True if a token is stored.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> GetAsync(CancellationToken ct) => Ok(ApiResponse<bool>.Ok(await keys.ExistsAsync(ct)));

    /// <summary>Stores the token (in the connector's vault); audited without the token.</summary>
    /// <response code="200">Stored.</response>
    /// <response code="400">Invalid token.</response>
    [HttpPut]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> SetAsync([FromBody] PrometheusKeyRequest request, CancellationToken ct)
    {
        var token = (request.Key ?? "").Trim();
        if (token.Length is < 8 or > 500 || token.Any(char.IsWhiteSpace))
            throw Exceptions.ApiException.Validation(Entities.Resources.Messages.Prometheus_KeyInvalid);
        await keys.SetAsync(token, users.Current, ct);
        await audit.LogAsync(users.Current, AuditActions.SettingUpdate, AuditEntityTypes.Setting, PrometheusKeyStore.RowKey,
            new AuditContext { EntityName = "Jeton de Prometheus", Detail = AuditDetail.Of(nameof(Entities.Resources.Messages.AuditText_Prometheus_KeySet)) });
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Removes the token; audited.</summary>
    /// <response code="200">Removed.</response>
    [HttpDelete]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(CancellationToken ct)
    {
        await keys.DeleteAsync(ct);
        await audit.LogAsync(users.Current, AuditActions.SettingUpdate, AuditEntityTypes.Setting, PrometheusKeyStore.RowKey,
            new AuditContext { EntityName = "Jeton de Prometheus", Detail = AuditDetail.Of(nameof(Entities.Resources.Messages.AuditText_Prometheus_KeyRemoved)) });
        return Ok(ApiResponse<bool>.Ok(false));
    }
}

/// <summary>Prometheus access token.</summary>
public sealed record PrometheusKeyRequest
{
    public string? Key { get; init; }

    /// <summary>Never the token in a log.</summary>
    public override string ToString() => "PrometheusKeyRequest { Key = *** }";
}
