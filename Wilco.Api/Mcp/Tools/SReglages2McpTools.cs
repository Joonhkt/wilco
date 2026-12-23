using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: settings and integrations": Prometheus scrape token (state, removal) and Settings page.
///     The scrape token is only created on screen (shown a single time, never by a key); the security settings and the application's
///     address remain refused to a key, by the service and by the action, like the API.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class SReglages2McpTools(InfraMcpGate gate, IApiTokenService tokens, ISettingsService settings, ILogger<SReglages2McpTools> logger)
    : SReglagesMcpBase(gate, logger)
{
    private const string KeyHelp = "Setting key, as listed by list_settings.";

    [McpServerTool(Name = "get_prometheus_collect", Title = "Get the Prometheus collect state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether the /metrics page is open and a Prometheus collect token is active: created, expiry, last call, hint. Never the token.")]
    [McpMirror(typeof(PrometheusCollectController), nameof(PrometheusCollectController.GetAsync))]
    public Task<string> GetPrometheusCollectAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(PrometheusCollectController.StatusOf(settings, await PrometheusCollectController.CollectTokensAsync(tokens, ct)),
            InfraMcpRules.MaxLimit, true), ct);

    [McpServerTool(Name = "delete_prometheus_collect", Title = "Revoke the Prometheus collect token", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Revoke the Prometheus collect token: Prometheus can no longer read /metrics (a new one is made on the screen only). Ask the user to type Prometheus as confirmName.")]
    [McpMirror(typeof(PrometheusCollectController), nameof(PrometheusCollectController.DeleteAsync))]
    public Task<string> DeletePrometheusCollectAsync([Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            foreach (var old in await PrometheusCollectController.CollectTokensAsync(tokens, ct))
                await tokens.RevokeAnyAsync(old.Token.Id, Gate.User, ct);
            return InfraMcpRules.Done(Messages.Mcp_SReglages_PrometheusCollect, InfraMcpRules.Describe(PrometheusCollectController.StatusOf(settings, []), InfraMcpRules.MaxLimit, true));
        }, ct, () => InfraMcpRules.ConfirmsObject(confirmName, ObservabiliteRules.CollectTokenName));

    [McpServerTool(Name = "list_settings", Title = "List the settings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Settings of the Settings page (delays, thresholds, limits, options): key, value in use, default, bounds, choices and source; group filters on the group name.")]
    [McpMirror(typeof(SettingsController), nameof(SettingsController.GetAll))]
    public Task<string> ListSettingsAsync([Description("Part of a group name, e.g. Santé or Notifications. Omit for all.")] [MaxLength(64)] string? group = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(() => Task.FromResult(InfraMcpRules.SettingsText(settings.List(), group, InfraMcpRules.Limit(limit))), ct);

    [McpServerTool(Name = "set_setting", Title = "Set a setting", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set one setting (checked: type, bounds, choices). Security settings and the application address are refused to a key, like the API. Audited; the value before is given back.")]
    [McpMirror(typeof(SettingsController), nameof(SettingsController.SetAsync))]
    public Task<string> SetSettingAsync([Description(KeyHelp)] [Required] [MaxLength(128)] string key,
        [Description("New value, as text.")] [Required(AllowEmptyStrings = true)] [MaxLength(4000)] string value,
        [Description("Value read before (optional): refused if someone changed it since.")] [MaxLength(4000)] string? expectedValue = null, CancellationToken ct = default) =>
        WriteAsync(() => SReglages1McpTools.SetSettingAsync(settings, Gate.User, SettingsController.Generic(key.Trim()), value, expectedValue, ct), ct);

    [McpServerTool(Name = "reset_setting", Title = "Reset a setting", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Put one setting back to the server value or the default, like the screen. Security settings are refused to a key. Audited; the value before is given back.")]
    [McpMirror(typeof(SettingsController), nameof(SettingsController.ResetAsync))]
    public Task<string> ResetSettingAsync([Description(KeyHelp)] [Required] [MaxLength(128)] string key, CancellationToken ct = default) =>
        WriteAsync(() => SReglages1McpTools.ResetSettingAsync(settings, Gate.User, SettingsController.Generic(key.Trim()), ct), ct);
}
