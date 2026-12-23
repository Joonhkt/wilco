using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Services.PublicAddress;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: settings and common": notification rules, public address, sign-in methods, probes, bin,
///     webhooks (my SSH keys: in `EcrReglagesCommunMcpTools`, without the infrastructure read right, like add/delete). Reads only: each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />)
///     and calls the same service. These reads carry secrets (webhooks, sign-in, directory): the output is that of the screen's DTOs, a
///     secret there is "set / not set" (<c>secretFlags</c>), never its value nor a webhook address.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectReglagesCommunMcpTools(
    InfraMcpGate gate,
    INotificationRulesService rules,
    INotificationPendingService pending,
    INotificationSilenceService silences,
    IPublicAddressService publicAddress,
    ISignInMethodStore signIn,
    ISondesService probes,
    IGatusClient gatus,
    IClientRegistry clients,
    IAccessContext access,
    ITrashService trash,
    IWebhookService webhooks,
    ILogger<LectReglagesCommunMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private readonly ILogger _Logger = logger;

    [McpServerTool(Name = "get_notification_rule", Title = "Get the notification rules", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Notification rules: each event with its channels (health, report, immediate), systems, webhooks by name and threshold, the defaults and the systems set up.")]
    [McpMirror(typeof(NotificationRulesController), nameof(NotificationRulesController.GetAsync))]
    public Task<string> GetNotificationRuleAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rules.GetAsync(ct), InfraMcpRules.Limit(limit), true), ct);

    [McpServerTool(Name = "get_notification_rule_pending", Title = "Get the notifications waiting", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Notifications not sent yet, with the reason for each: datacenter silenced, not immediate, no system, maintenance, node offline, waiting for the duration, next pass.")]
    [McpMirror(typeof(NotificationRulesController), nameof(NotificationRulesController.PendingAsync))]
    public Task<string> GetNotificationRulePendingAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await pending.GetAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_notification_silence", Title = "Get the notification silence of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Until when the notifications of a datacenter are silenced and by whom (nothing when they are not).")]
    [McpMirror(typeof(NotificationSilenceController), nameof(NotificationSilenceController.GetAsync))]
    public Task<string> GetNotificationSilenceAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await silences.GetAsync(dc, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_public_address", Title = "Get the public address of the application", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Public address of the application: the one in use, where it comes from (environment or setting), the one of the environment, and the sign-in providers whose return address depends on it.")]
    [McpMirror(typeof(PublicAddressController), nameof(PublicAddressController.GetAsync))]
    public Task<string> GetPublicAddressAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await publicAddress.GetAsync(ct), InfraMcpRules.MaxLimit, true), ct);

    [McpServerTool(Name = "get_sign_in_method", Title = "Get the sign-in methods", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Sign-in methods: local accounts, emergency accounts (login only), OpenID providers and the directory. A secret or password reads set or not set, never its value.")]
    [McpMirror(typeof(SignInMethodsController), nameof(SignInMethodsController.GetAsync))]
    public Task<string> GetSignInMethodAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await signIn.GetAsync(ct), InfraMcpRules.Limit(limit), true), ct);

    [McpServerTool(Name = "get_probe_alerts", Title = "Get the alerts of the probes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Alert channels of the Gatus probes per client: Teams, mail address, webhook (turned on or not; no address of a webhook).")]
    [McpMirror(typeof(SondesController), nameof(SondesController.GetAlertsAsync))]
    public Task<string> GetProbeAlertsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await probes.GetAlertsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_probe_config", Title = "Get the Gatus file", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Gatus file written from the probes: where it is, its fingerprint, the variables to set in Gatus (names only) and its lines. Header and body values are hidden.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.GetConfigAsync))]
    public Task<string> GetProbeConfigAsync([Description("Maximum number of lines of the file (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.GatusConfig(await probes.GetConfigAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_probe_migration", Title = "Preview the move of Uptime Kuma monitors", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Uptime Kuma monitors that could move to Gatus probes: which are ready, their type and target, the client and the reason when not. Nothing is migrated.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.PreviewMigrationAsync))]
    public Task<string> PreviewProbeMigrationAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await probes.PreviewMigrationAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_probe_status", Title = "Get the live state of the probes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Live state read from Gatus: each probe healthy or not, last check, uptime, certificate days, failed condition. Optional client code; without the integrations right, a client is required.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.GetStatusAsync))]
    public Task<string> GetProbeStatusAsync([Description("Client code; omit for all.")] [MaxLength(64)] string? client = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(_Logger, async () =>
        {
            await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(GetProbeStatusAsync)), new McpTarget(""), "get_probe_status", false, ct);
            var code = TextRules.NullIfBlank(client);
            // Same rule as the page (body of the action, which the gate does not replay): without "Integrations", the client seen only.
            var manages = UserRoles.ManageIntegrations.Split(',').Any(Gate.User.Roles.Contains);
            bool allowed;
            try
            {
                allowed = await SondesController.CanReadAsync(manages, access.Current, code, clients, ct);
            }
            catch (ApiException ex)
            {
                throw new McpException(ex.Message, ex);
            }

            if (!allowed)
                throw new McpException(code is null ? Messages.Mcp_Probe_ClientRequired : F(Messages.Clients_Error_NotFound, code));
            var all = await gatus.GetEndpointsAsync(ct);
            // With a given client, only its probes (Gatus group = client code), like the API.
            IReadOnlyList<GatusEndpointDto> shown = code is null ? all : [.. all.Where(e => string.Equals(e.Group, code, StringComparison.OrdinalIgnoreCase))];
            return InfraMcpRules.Describe(shown, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "list_trash", Title = "List the trash", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Deleted items that can still be restored (walls, firewall profiles, schedules, themes, probes): id, kind, name, who deleted them, when and days left.")]
    [McpMirror(typeof(TrashController), nameof(TrashController.ListAsync))]
    public Task<string> ListTrashAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await trash.ListAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_webhooks", Title = "List the webhooks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Webhooks set up: id, name, format, host, on or off, last test. The address and the secret read set or not set, never their value.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.GetAllAsync))]
    public Task<string> ListWebhooksAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await webhooks.GetAllAsync(ct), InfraMcpRules.Limit(limit), true), ct);
}
