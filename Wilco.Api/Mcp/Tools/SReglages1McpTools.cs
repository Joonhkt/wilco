using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: settings and integrations": AI key, export and check of the configuration, demo
///     package, Grafana, integrations, Loki and steering settings. Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />) and calls the same service (or the same core of the controller). A secret (key, token, password) is an
///     argument that never comes back out: not in a response, the audit or a log; only "set / not set" can be read. The export never carries the
///     secrets or the database (refused to a key by the API); import remains closed to keys. The class requires no role: the gate checks those of
///     each action and traces its refusals.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class SReglages1McpTools(
    InfraMcpGate gate,
    IAiExplainService ai,
    IConfigurationTransferService transfer,
    IGrafanaService grafana,
    IGrafanaTokenStore grafanaToken,
    IIntegrationService integrations,
    ILokiCredentialStore lokiCredential,
    ILokiClient loki,
    ISettingsService settings,
    IAuditService audit,
    ILogger<SReglages1McpTools> logger) : SReglagesMcpBase(gate, logger)
{
    private const string AiKeyName = "Claude";
    private const string TypeHelp = "Integration: Smtp, Teams, Odoo, Semaphore, Guacamole, UptimeKuma, Gatus or Terrakube.";
    private const string CredentialHelp = "Password, token or key of the integration (Teams: the full webhook address). Omit to keep the saved one. Never logged, never returned.";
    private const string OptionsHelp = "JSON object of the options to change (names as in list_integrations, camelCase), e.g. {\"fromAddress\":\"it@example.com\"}. Omit to keep them.";
    private const string KeyHelp = "Setting key, as listed.";
    private const string ExpectedHelp = "Value read before (optional): refused if someone changed it since.";

    // ------------------------------------------------------------------ IA

    [McpServerTool(Name = "get_ai_key", Title = "Get the AI key state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Where the Claude API key of the AI help comes from (settings, server variable, demo, none) and whether the help is on. Never the key.")]
    [McpMirror(typeof(AiKeyController), nameof(AiKeyController.GetAsync))]
    public Task<string> GetAiKeyAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ai.GetStatusAsync(ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "set_ai_key", Title = "Set the AI key", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Save the Claude API key of the AI help (stored encrypted, replaces the saved one). Audited without the key; only its source shows afterwards.")]
    [McpMirror(typeof(AiKeyController), nameof(AiKeyController.SetKeyAsync))]
    public Task<string> SetAiKeyAsync([Description("Claude API key. Never logged, never returned.")] [Required] [MaxLength(500)] string key, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(Messages.Mcp_SReglages_AiKey, InfraMcpRules.Describe(await ai.SetKeyAsync(key, Gate.User, ct), InfraMcpRules.MaxLimit)), ct);

    [McpServerTool(Name = "delete_ai_key", Title = "Remove the AI key", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove the Claude API key saved in the settings (a server variable stays read). Ask the user to type Claude and pass it as confirmName.")]
    [McpMirror(typeof(AiKeyController), nameof(AiKeyController.DeleteKeyAsync))]
    public Task<string> DeleteAiKeyAsync([Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(Messages.Mcp_SReglages_AiKey, InfraMcpRules.Describe(await ai.DeleteKeyAsync(Gate.User, ct), InfraMcpRules.MaxLimit)), ct,
            () => InfraMcpRules.ConfirmsObject(confirmName, AiKeyName));

    // ------------------------------------------------------------------ export / import

    [McpServerTool(Name = "get_configuration_transfer", Title = "Get what an export holds", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Parts of the configuration an export can hold (settings, datacenters, rights, themes, schedules, firewall profiles, integrations), with their line counts.")]
    [McpMirror(typeof(ConfigurationTransferController), nameof(ConfigurationTransferController.GetAsync))]
    public Task<string> GetConfigurationTransferAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.TransferText(await transfer.SummaryAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "export_configuration_transfer", Title = "Export the configuration", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Export the chosen parts (keys of get_configuration_transfer) as a .zip in base 64, without any secret (secrets and the full database are never exported by a key). Audited.")]
    [McpMirror(typeof(ConfigurationTransferController), nameof(ConfigurationTransferController.ExportAsync))]
    public Task<string> ExportConfigurationTransferAsync([Description("Part keys, e.g. reglages, themes.")] [Required] [MaxLength(10)] string[] parts, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.ExportText(await transfer.ExportAsync(new ConfigurationExportRequest
        {
            Parts = [.. parts.Select(p => (p ?? "").Trim()).Where(p => p.Length > 0)], Secrets = ConfigurationSecrets.Excluded, Database = false
        }, Gate.User, ct)), ct);

    [McpServerTool(Name = "verify_configuration_transfer", Title = "Check a configuration file", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Check an export file part by part (added, replaced, unchanged, removed, ignored) without writing anything. Importing stays on the screen, never by a key.")]
    [McpMirror(typeof(ConfigurationTransferController), nameof(ConfigurationTransferController.VerifyAsync))]
    public Task<string> VerifyConfigurationTransferAsync([Description("The .zip file in base 64, as given by export_configuration_transfer.")] [Required] [MaxLength(64 * 1024 * 1024)] string contentBase64,
        [Description("Export password of a file with encrypted secrets. Never logged, never returned.")] [MaxLength(200)] string? password = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.TransferText(await transfer.ImportAsync(new ConfigurationImportRequest { ContentBase64 = contentBase64.Trim(), Password = password },
            apply: false, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_configuration_transfer_demo", Title = "Can the demo package load", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether the demo package can be loaded (demo image, database with no datacenter).")]
    [McpMirror(typeof(ConfigurationTransferController), nameof(ConfigurationTransferController.DemoAsync))]
    public Task<string> GetConfigurationTransferDemoAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await transfer.DemoAsync(ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "load_configuration_transfer_demo", Title = "Load the demo package", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Load the demo package (merged, no arming): demo only, on a database with no datacenter. Audited.")]
    [McpMirror(typeof(ConfigurationTransferController), nameof(ConfigurationTransferController.LoadDemoAsync))]
    public Task<string> LoadConfigurationTransferDemoAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(Messages.Mcp_SReglages_Demo, InfraMcpRules.TransferText(await transfer.LoadDemoAsync(Gate.User, ct), InfraMcpRules.Limit(limit))), ct);

    // ------------------------------------------------------------------ Grafana

    [McpServerTool(Name = "get_grafana", Title = "Get the Grafana state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Grafana set up or not, token stored or not, the dashboards provided and their last push (Grafana is not called). Never the token.")]
    [McpMirror(typeof(GrafanaController), nameof(GrafanaController.GetAsync))]
    public Task<string> GetGrafanaAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await grafana.StatusAsync(false, ct), InfraMcpRules.MaxLimit, true), ct);

    [McpServerTool(Name = "set_grafana_token", Title = "Set the Grafana token", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Store the Grafana service account token in the vault (8 to 2000 characters, no space), replacing the saved one. Audited without the token.")]
    [McpMirror(typeof(GrafanaController), nameof(GrafanaController.SetTokenAsync))]
    public Task<string> SetGrafanaTokenAsync([Description("Grafana service account token. Never logged, never returned.")] [Required] [MaxLength(2000)] string token, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await GrafanaController.SetTokenCoreAsync(grafanaToken, audit, Gate.User, token, ct);
            return InfraMcpRules.Done(Messages.Mcp_SReglages_GrafanaToken, InfraMcpRules.Describe(await grafana.StatusAsync(false, ct), InfraMcpRules.MaxLimit, true));
        }, ct);

    [McpServerTool(Name = "test_grafana", Title = "Test Grafana", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Test the connection and read each provided dashboard in Grafana (read only): says which ones were changed there, or why Grafana does not answer.")]
    [McpMirror(typeof(GrafanaController), nameof(GrafanaController.TestAsync))]
    public Task<string> TestGrafanaAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await grafana.StatusAsync(true, ct), InfraMcpRules.MaxLimit, true), ct);

    [McpServerTool(Name = "push_grafana", Title = "Push the dashboards to Grafana", Destructive = true, Idempotent = true, OpenWorld = true)]
    [Description("Push the provided dashboards into their Grafana folder, replacing those already there (even if changed in Grafana: see test_grafana first). Audited.")]
    [McpMirror(typeof(GrafanaController), nameof(GrafanaController.PushAsync))]
    public Task<string> PushGrafanaAsync(CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(Messages.Mcp_SReglages_GrafanaPushed,
            InfraMcpRules.Describe(await GrafanaController.PushCoreAsync(grafana, audit, Gate.User, ct), InfraMcpRules.MaxLimit, true)), ct);

    // ------------------------------------------------------------------ integrations

    [McpServerTool(Name = "list_integrations", Title = "List the integrations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Settings of each integration (mail, Teams, Odoo, client connectors): address, account, options, state and last test; a secret only as set or not set.")]
    [McpMirror(typeof(IntegrationsController), nameof(IntegrationsController.GetAllAsync))]
    public Task<string> ListIntegrationsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await integrations.GetAllAsync(ct), InfraMcpRules.Limit(limit), true), ct);

    [McpServerTool(Name = "save_integration", Title = "Save an integration", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Save the settings of an integration; what is left out is kept, the secret included (a saved secret is only sent to its own address). Audited without the secret.")]
    [McpMirror(typeof(IntegrationsController), nameof(IntegrationsController.SaveAsync))]
    public Task<string> SaveIntegrationAsync([Description(TypeHelp)] [AllowedValues(_Smtp, _Teams, _Odoo, _Semaphore, _Guacamole, _UptimeKuma, _Gatus, _Terrakube)] string type,
        [Description("Turned on. Omit to keep it.")] bool? enabled = null,
        [Description("Address of the service. Omit to keep it.")] [MaxLength(2000)] string? url = null,
        [Description("Port (mail). Omit to keep it.")] [Range(1, 65535)] int? port = null,
        [Description("Account name. Omit to keep it.")] [MaxLength(320)] string? username = null,
        [Description(CredentialHelp)] [MaxLength(4000)] string? secret = null,
        [Description("True: remove the saved password, token or key.")] bool forgetCredential = false,
        [Description(OptionsHelp)] [MaxLength(8000)] string? options = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var kind = Enum.Parse<IntegrationType>(type);
            var request = await RequestAsync(kind, enabled, url, port, username, secret, forgetCredential, options, ct);
            var saved = await integrations.SaveAsync(kind, request, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SReglages_Integration, kind), InfraMcpRules.Describe(saved, InfraMcpRules.MaxLimit, true));
        }, ct);

    [McpServerTool(Name = "test_integration", Title = "Test an integration", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Test an integration with its saved settings and those given (test mail, Teams message, Odoo connection, connector read): nothing is saved. Says whether it worked.")]
    [McpMirror(typeof(IntegrationsController), nameof(IntegrationsController.TestAsync))]
    public Task<string> TestIntegrationAsync([Description(TypeHelp)] [AllowedValues(_Smtp, _Teams, _Odoo, _Semaphore, _Guacamole, _UptimeKuma, _Gatus, _Terrakube)] string type,
        [Description("Address of the service. Omit to use the saved one.")] [MaxLength(2000)] string? url = null,
        [Description("Port (mail). Omit to use the saved one.")] [Range(1, 65535)] int? port = null,
        [Description("Account name. Omit to use the saved one.")] [MaxLength(320)] string? username = null,
        [Description(CredentialHelp)] [MaxLength(4000)] string? secret = null,
        [Description(OptionsHelp)] [MaxLength(8000)] string? options = null,
        [Description("Mail: recipient of the test mail (default: the user).")] [MaxLength(320)] string? to = null,
        [Description("Odoo: also create a test ticket.")] bool createTicket = false,
        [Description("Only check that the service answers at the address (no account, not kept as last test).")] bool addressOnly = false,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var kind = Enum.Parse<IntegrationType>(type);
            var request = await RequestAsync(kind, true, url, port, username, secret, false, options, ct);
            var result = await integrations.TestAsync(kind, new IntegrationTestRequest { Settings = request, To = to, CreateTicket = createTicket, AddressOnly = addressOnly },
                Gate.User, ct);
            return InfraMcpRules.TransferText(result, InfraMcpRules.MaxLimit);
        }, ct);

    // ------------------------------------------------------------------ Loki

    [McpServerTool(Name = "get_loki", Title = "Get the Loki state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Loki set up or not, its password or token stored or not. Never the secret.")]
    [McpMirror(typeof(LokiController), nameof(LokiController.GetAsync))]
    public Task<string> GetLokiAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await LokiController.StatusOfAsync(loki, lokiCredential, null, ct), InfraMcpRules.MaxLimit, true), ct);

    [McpServerTool(Name = "set_loki_secret", Title = "Set the Loki secret", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Store the Loki password or token in the vault (no space, at most 2000 characters), replacing the saved one. Audited without the secret.")]
    [McpMirror(typeof(LokiController), nameof(LokiController.SetSecretAsync))]
    public Task<string> SetLokiSecretAsync([Description("Loki password or token. Never logged, never returned.")] [Required] [MaxLength(2000)] string secret, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await LokiController.SetSecretCoreAsync(lokiCredential, audit, Gate.User, secret, ct);
            return InfraMcpRules.Done(Messages.Mcp_SReglages_LokiSecret, InfraMcpRules.Describe(await LokiController.StatusOfAsync(loki, lokiCredential, null, ct), InfraMcpRules.MaxLimit, true));
        }, ct);

    [McpServerTool(Name = "test_loki", Title = "Test Loki", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Test the connection: read the Loki labels with the settings in use (read only); says why Loki does not answer.")]
    [McpMirror(typeof(LokiController), nameof(LokiController.TestAsync))]
    public Task<string> TestLokiAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await LokiController.TestCoreAsync(loki, lokiCredential, ct), InfraMcpRules.MaxLimit, true), ct);

    // ------------------------------------------------------------------ pilotage

    [McpServerTool(Name = "list_pilotage_settings", Title = "List the steering settings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Settings of the steering group (costs, reference node, assumptions, snapshots): key, value in use, default, bounds and source.")]
    [McpMirror(typeof(PilotageSettingsController), nameof(PilotageSettingsController.GetAll))]
    public Task<string> ListPilotageSettingsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(() => Task.FromResult(InfraMcpRules.SettingsText(settings.List().Where(s => s.Group == Entities.Settings.SettingGroups.Pilotage), null,
            InfraMcpRules.Limit(limit))), ct);

    [McpServerTool(Name = "set_pilotage_setting", Title = "Set a steering setting", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set a setting of the steering group (checked: type, bounds, choices); any other setting is refused. Audited; the value before is given back.")]
    [McpMirror(typeof(PilotageSettingsController), nameof(PilotageSettingsController.SetAsync))]
    public Task<string> SetPilotageSettingAsync([Description(KeyHelp)] [Required] [MaxLength(128)] string key,
        [Description("New value, as text.")] [Required(AllowEmptyStrings = true)] [MaxLength(4000)] string value,
        [Description(ExpectedHelp)] [MaxLength(4000)] string? expectedValue = null, CancellationToken ct = default) =>
        WriteAsync(() =>
        {
            PilotageSettingsController.EnsurePilotage(key.Trim());
            return SetSettingAsync(settings, Gate.User, key.Trim(), value, expectedValue, ct);
        }, ct);

    [McpServerTool(Name = "reset_pilotage_setting", Title = "Reset a steering setting", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Put a setting of the steering group back to the server value or the default, like the screen. Audited; the value before is given back.")]
    [McpMirror(typeof(PilotageSettingsController), nameof(PilotageSettingsController.ResetAsync))]
    public Task<string> ResetPilotageSettingAsync([Description(KeyHelp)] [Required] [MaxLength(128)] string key, CancellationToken ct = default) =>
        WriteAsync(() =>
        {
            PilotageSettingsController.EnsurePilotage(key.Trim());
            return ResetSettingAsync(settings, Gate.User, key.Trim(), ct);
        }, ct);

    // ------------------------------------------------------------------ commun

    private const string _Smtp = nameof(IntegrationType.Smtp), _Teams = nameof(IntegrationType.Teams), _Odoo = nameof(IntegrationType.Odoo),
        _Semaphore = nameof(IntegrationType.Semaphore), _Guacamole = nameof(IntegrationType.Guacamole), _UptimeKuma = nameof(IntegrationType.UptimeKuma),
        _Gatus = nameof(IntegrationType.Gatus), _Terrakube = nameof(IntegrationType.Terrakube);

    /// <summary>Saved settings of the integration, then what is given (secret omitted: the saved one, kept by the service).</summary>
    private async Task<IntegrationUpsertRequest> RequestAsync(IntegrationType kind, bool? enabled, string? url, int? port, string? username, string? secret,
        bool forget, string? options, CancellationToken ct)
    {
        var current = (await integrations.GetAllAsync(ct)).First(i => i.Type == kind);
        var (request, error) = InfraMcpRules.IntegrationRequest(current, enabled, url, port, username, secret, forget, options);
        return request ?? throw new McpException(error!);
    }

    /// <summary>Setting saved like the screen ("changed since" check, service validation, audit), re-read with its previous value.</summary>
    internal static async Task<string> SetSettingAsync(ISettingsService settings, AppUser user, string key, string value, string? expected, CancellationToken ct)
    {
        var before = settings.List().FirstOrDefault(s => s.Key == key)?.Value;
        var saved = await settings.SetAsync(SettingsConcurrency.Checked(settings, key, new SettingUpdateRequest { Value = value, ExpectedValue = expected }), value, user, ct);
        return SettingDone(saved, before);
    }

    /// <summary>Setting back to the server value or to the default, re-read with its previous value.</summary>
    internal static async Task<string> ResetSettingAsync(ISettingsService settings, AppUser user, string key, CancellationToken ct)
    {
        var before = settings.List().FirstOrDefault(s => s.Key == key)?.Value;
        return SettingDone(await settings.ResetAsync(key, user, ct), before);
    }

    private static string SettingDone(SettingDto saved, string? before) =>
        InfraMcpRules.Done(F(Messages.Mcp_SReglages_Setting, saved.Label), InfraMcpRules.SettingLine(saved) + Environment.NewLine + F(Messages.Mcp_SReglages_Before, before ?? "—"));
}
