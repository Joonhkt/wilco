using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Grafana (optional): service account token stored in the vault (never sent back, never logged), test, and "Push to
///     Grafana" (four provided dashboards, "Wilco" folder, fixed identifiers). The address is a catalog parameter (Settings › Observability).
/// </summary>
[ApiController]
[Route("api/grafana")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class GrafanaController(IGrafanaService grafana, IGrafanaTokenStore token, IAuditService audit, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Local state: configured or not, token in the vault or not, provided dashboards and their last push (Grafana is not called).</summary>
    /// <response code="200">State.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<GrafanaStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GrafanaStatusDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<GrafanaStatusDto>.Ok(await grafana.StatusAsync(false, ct)));

    /// <summary>Stores the token in the vault; audited without the token.</summary>
    /// <response code="200">State.</response>
    /// <response code="400">Token empty, too long or containing spaces.</response>
    [HttpPut("token")]
    [ProducesResponseType(typeof(ApiResponse<GrafanaStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GrafanaStatusDto>>> SetTokenAsync([FromBody] GrafanaTokenRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await SetTokenCoreAsync(token, audit, users.Current, request.Token, ct);
        return Ok(ApiResponse<GrafanaStatusDto>.Ok(await grafana.StatusAsync(false, ct)));
    }

    /// <summary>Removes the token from the vault; audited.</summary>
    /// <response code="200">State.</response>
    [HttpDelete("token")]
    [ProducesResponseType(typeof(ApiResponse<GrafanaStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GrafanaStatusDto>>> DeleteTokenAsync(CancellationToken ct)
    {
        await token.DeleteAsync(ct);
        await LogAsync(audit, users.Current, nameof(Entities.Resources.Messages.AuditText_Grafana_TokenRemoved));
        return Ok(ApiResponse<GrafanaStatusDto>.Ok(await grafana.StatusAsync(false, ct)));
    }

    /// <summary>Tests the connection and reads the version of each dashboard in Grafana (read-only): says which ones were modified there.</summary>
    /// <response code="200">State, with the reason if Grafana does not respond.</response>
    [HttpPost("test")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<GrafanaStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GrafanaStatusDto>>> TestAsync(CancellationToken ct) =>
        Ok(ApiResponse<GrafanaStatusDto>.Ok(await grafana.StatusAsync(true, ct)));

    /// <summary>Pushes the four provided dashboards into the "Wilco" folder (replaces existing ones, after they have been listed by the test); audited.</summary>
    /// <response code="200">State, one error per refused dashboard.</response>
    /// <response code="400">Grafana or its token are not configured.</response>
    [HttpPost("push")]
    [ProducesResponseType(typeof(ApiResponse<GrafanaStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GrafanaStatusDto>>> PushAsync(CancellationToken ct) =>
        Ok(ApiResponse<GrafanaStatusDto>.Ok(await PushCoreAsync(grafana, audit, users.Current, ct)));

    /// <summary>Token checked (8 to 2 000 characters, no space), stored in the vault, audited without it: the screen and the MCP tool set_grafana_token.</summary>
    internal static async Task SetTokenCoreAsync(IGrafanaTokenStore token, IAuditService audit, AppUser user, string raw, CancellationToken ct)
    {
        var value = (raw ?? "").Trim();
        if (value.Length is < 8 or > 2000 || value.Any(char.IsWhiteSpace))
            throw ApiException.Validation(Entities.Resources.Messages.Grafana_TokenInvalid);
        await token.SetAsync(value, user, ct);
        await LogAsync(audit, user, nameof(Entities.Resources.Messages.AuditText_Grafana_TokenSet));
    }

    /// <summary>Push of the dashboards, refused without address or token, audited with the number pushed: the screen and the MCP tool push_grafana.</summary>
    internal static async Task<GrafanaStatusDto> PushCoreAsync(IGrafanaService grafana, IAuditService audit, AppUser user, CancellationToken ct)
    {
        var before = await grafana.StatusAsync(false, ct);
        if (!before.Configured || !before.HasToken)
            throw ApiException.Validation(Entities.Resources.Messages.Grafana_NotConfigured);
        var after = await grafana.PushAsync(ct);
        var ok = after.Reached ? after.Dashboards.Count(d => d.Error is null) : 0;
        await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, GrafanaTokenStore.RowKey,
            new AuditContext { EntityName = "Tableaux Grafana", Detail = AuditDetail.Of(nameof(Entities.Resources.Messages.AuditText_Grafana_Pushed), ok, after.Dashboards.Count), Success = ok == after.Dashboards.Count });
        return after;
    }

    private static Task LogAsync(IAuditService audit, AppUser user, string what) =>
        audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, GrafanaTokenStore.RowKey,
            new AuditContext { EntityName = "Jeton de Grafana", Detail = AuditDetail.Of(what) });
}

/// <summary>
///     Prometheus scrape token: a personal API token named "Prometheus" that only carries the "Metrics" right, created from here
///     (shown only once, kept as a hash). Regenerating it revokes the old one; removing it stops scraping.
/// </summary>
[ApiController]
[Route("api/prometheus/collect")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadMetricsCollect)]
[Function(Capabilities.SettingsManage)]
public sealed class PrometheusCollectController(IApiTokenService tokens, IAccessContext access, ISettingsService settings, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>/metrics page open, scrape token active, last call (never the token): read-only admin or settings admin.</summary>
    /// <response code="200">State.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [Function(Capabilities.SettingsManage, Check = FunctionCheck.Everything, Or = Capabilities.AuditRead)]
    [ProducesResponseType(typeof(ApiResponse<PrometheusCollectDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PrometheusCollectDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<PrometheusCollectDto>.Ok(Status(await Current(ct))));

    /// <summary>Creates (or regenerates) the scrape token, opens the /metrics page if it is turned off; the token is only returned here.</summary>
    /// <response code="200">New token.</response>
    /// <response code="403">API tokens disabled, call made with a token, or temporary password.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [ProducesResponseType(typeof(ApiResponse<PrometheusCollectCreatedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PrometheusCollectCreatedDto>>> CreateAsync(CancellationToken ct)
    {
        if (PersonalTokenAuthenticationHandler.IsTokenRequest(HttpContext))
            throw ApiException.Forbidden(Entities.Resources.Messages.Error_ApiToken_ViaToken);
        var current = access.Required();
        if (!current.Active || current.MustChangePassword)
            throw ApiException.Forbidden(Entities.Resources.Messages.Error_ApiToken_PasswordFirst);
        var inputs = WilcoClaimsTransformation.InputsOf(HttpContext)
                     ?? throw ApiException.Forbidden(Entities.Resources.Messages.Error_ApiToken_Unavailable);
        // The key (metrics:r) requires admin or audit on all, more than "Settings": a clear refusal rather than a 400 "rights exceeded".
        if (!ApiTokenScopeMap.RolesAllow(ObservabiliteRules.CollectScope, inputs.TokenRoles, current.Grants))
            throw ApiException.Forbidden(Entities.Resources.Messages.Error_Prometheus_CollectNeedsAudit);
        var functions = current.Grants.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        var days = (await tokens.ListAsync(users.Current, functions, ct)).MaxDays;
        var created = await tokens.CreateAsync(inputs, current.DisplayName,
            new ApiTokenCreateRequest { Name = ObservabiliteRules.CollectTokenName, Days = days, Scope = ObservabiliteRules.CollectScope }, functions, users.Current, ct);
        // Revoked only once the new one is created: a refused creation leaves scraping running.
        foreach (var old in await Current(ct, created.Info.Id))
            await tokens.RevokeAnyAsync(old.Token.Id, users.Current, ct);
        if (!settings.GetBoolean(PrometheusSettings.MetricsEnabled))
            await settings.SetAsync(PrometheusSettings.MetricsEnabled.Key, "true", users.Current, ct);
        return Ok(ApiResponse<PrometheusCollectCreatedDto>.Ok(new PrometheusCollectCreatedDto { Token = created.Token, Status = Status([new ApiTokenAdminDto { Token = created.Info }]) }));
    }

    /// <summary>Revokes the scrape token: Prometheus can no longer read /metrics.</summary>
    /// <response code="200">State.</response>
    [HttpDelete]
    [AllowedWithoutAudit]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [ProducesResponseType(typeof(ApiResponse<PrometheusCollectDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PrometheusCollectDto>>> DeleteAsync(CancellationToken ct)
    {
        foreach (var old in await Current(ct))
            await tokens.RevokeAnyAsync(old.Token.Id, users.Current, ct);
        return Ok(ApiResponse<PrometheusCollectDto>.Ok(Status([])));
    }

    private Task<IReadOnlyList<ApiTokenAdminDto>> Current(CancellationToken ct, long? except = null) => CollectTokensAsync(tokens, ct, except);

    private PrometheusCollectDto Status(IReadOnlyList<ApiTokenAdminDto> active) => StatusOf(settings, active);

    /// <summary>Active scrape tokens (exact name and right), except <paramref name="except" />: the screen and the MCP tools.</summary>
    internal static async Task<IReadOnlyList<ApiTokenAdminDto>> CollectTokensAsync(IApiTokenService tokens, CancellationToken ct, long? except = null) =>
        [.. (await tokens.ListAllAsync(ct)).Where(t => ObservabiliteRules.IsCollectToken(t.Token.Name, t.Token.Scope) && t.Token.Id != except)];

    /// <summary>State of scraping (never the token): the screen and the MCP tools.</summary>
    internal static PrometheusCollectDto StatusOf(ISettingsService settings, IReadOnlyList<ApiTokenAdminDto> active)
    {
        var newest = active.OrderByDescending(t => t.Token.CreatedAt).FirstOrDefault()?.Token;
        return new PrometheusCollectDto
        {
            MetricsEnabled = settings.GetBoolean(PrometheusSettings.MetricsEnabled), HasToken = newest is not null, CreatedAt = newest?.CreatedAt,
            ExpiresAt = newest?.ExpiresAt, LastCallAt = newest?.LastUsedAt, Hint = newest?.Hint
        };
    }
}
