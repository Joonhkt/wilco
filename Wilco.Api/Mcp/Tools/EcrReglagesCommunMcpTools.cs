using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: settings and common": notification rules and cut-off per datacenter, probes (pause, alerts,
///     writing of the file, migration), bin, webhooks and the list of my SSH keys. Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />), its rate limit and its audited refusals, and calls the same service. Nothing there talks to Proxmox: no arming, except cutting the notifications
///     of a production, which asks a person first. The roles of each tool are those of its action, checked by the gate (refusals audited): the class requires none,
///     otherwise the SDK would refuse without a trace (and the list of my SSH keys is open to any signed-in person).
///     The address and the secret of a webhook are arguments that never come back out (response, audit, log); a deletion requires the name
///     retyped by the person, and "Empty the bin" goes through a preview then its identifier.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed partial class EcrReglagesCommunMcpTools(
    InfraMcpGate gate,
    INotificationRulesService rules,
    INotificationSilenceService silences,
    ISondesService probes,
    ITrashService trash,
    IWebhookService webhooks,
    ILaboService labo,
    IInventoryService inventory,
    ILogger<EcrReglagesCommunMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Typed = "The exact name asked, typed by the user to confirm (never filled in by you).";
    private const string UrlHelp = "Full address (https://...), often carrying a token. Never logged, never returned.";
    private const string SecretHelp = "Signing secret of the X-Wilco-Signature header. Never logged, never returned.";
    private const string FormatHelp = "Payload format.";
    private const int Shown = 50;

    [GeneratedRegex("^TechnicalDetails$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Technical();

    // ------------------------------------------------------------------ notifications

    [McpServerTool(Name = "save_notification_rule", Title = "Set a notification rule", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the rule of one event (event ids in get_notification_rule): Health, report, immediate send, systems (Smtp, Teams, Odoo), webhooks by id, threshold. What is left out is kept.")]
    [McpMirror(typeof(NotificationRulesController), nameof(NotificationRulesController.SaveAsync))]
    public Task<string> SaveNotificationRuleAsync([Description("Event id, as listed by get_notification_rule.")] [Required] [MaxLength(64)] string eventId,
        [Description("Show it in Health. Omit to keep it.")] bool? health = null,
        [Description("Cite it in the weekly report. Omit to keep it.")] bool? report = null,
        [Description("Send it at once to the systems. Omit to keep it.")] bool? immediate = null,
        [Description("Systems: Smtp, Teams, Odoo. Omit to keep them; empty list: none.")] [MaxLength(5)] string[]? systems = null,
        [Description("Webhook ids (see list_webhooks). Omit to keep them; empty list: none.")] [MaxLength(50)] string[]? webhookIds = null,
        [Description("Threshold in the unit of the event. Omit to keep it.")] [Range(0, 1_000_000)] int? threshold = null,
        [Description("True: back to the default threshold.")] bool defaultThreshold = false, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var (list, error) = InfraMcpRules.NotificationSystems(systems);
            var current = (await rules.RulesAsync(ct)).FirstOrDefault(r => string.Equals(r.EventId, eventId.Trim(), StringComparison.Ordinal))
                          ?? throw ApiException.Validation(F(Messages.Notif_UnknownEvent, eventId.Trim()));
            IReadOnlyList<string>? hooks = webhookIds is null ? null : [.. webhookIds.Select(w => (w ?? "").Trim()).Where(w => w.Length > 0).Distinct(StringComparer.Ordinal)];
            var merged = InfraMcpRules.MergeNotificationRule(current, health, report, immediate, systems is null ? null : list ?? throw new McpException(error!), hooks,
                threshold, defaultThreshold);
            var saved = await rules.SaveAsync(new NotificationRulesUpdate { Rules = [merged] }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_Rule, current.EventId), InfraMcpRules.Describe(saved.Rules.First(r => r.EventId == current.EventId), Shown));
        }, ct);

    [McpServerTool(Name = "set_notification_silence", Title = "Silence the notifications of a datacenter", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Cut the notifications of a datacenter for 1 hour, 4 hours or until the next 8 am (at most the duration of the settings). Audited." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(NotificationSilenceController), nameof(NotificationSilenceController.SetAsync))]
    public Task<string> SetNotificationSilenceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("How long.")] [AllowedValues(nameof(NotificationSilenceChoice.OneHour), nameof(NotificationSilenceChoice.FourHours), nameof(NotificationSilenceChoice.UntilEight))]
        string choice, [Description("Critical events (node offline, quorum lost, HA error, storage full or unreachable) are still sent during the silence. Default true.")]
        bool allowCritical = true, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc =>
        {
            var name = InfraMcpRules.SilenceName(dc.Name, Enum.Parse<NotificationSilenceChoice>(choice), allowCritical);
            return await gate.RunArmedAsync([new McpGesture(await inventory.GetDatacenterAsync(dc.Id, ct), TokenArmingRules.NotificationsSilence, null, name)], async () =>
                InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_Silence, dc.Name), InfraMcpRules.Describe(
                    await silences.SetAsync(dc.Id, new NotificationSilenceRequest { Choice = Enum.Parse<NotificationSilenceChoice>(choice), AllowCritical = allowCritical }, gate.User, ct),
                    Shown)), ct);
        }, ct);

    [McpServerTool(Name = "clear_notification_silence", Title = "Restore the notifications of a datacenter", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("End the silence of the notifications of a datacenter: they are sent again. Audited.")]
    [McpMirror(typeof(NotificationSilenceController), nameof(NotificationSilenceController.ClearAsync))]
    public Task<string> ClearNotificationSilenceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc => InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_SilenceCleared, dc.Name), InfraMcpRules.Describe(
            await silences.ClearAsync(dc.Id, gate.User, ct), Shown)), ct);

    // ------------------------------------------------------------------ sondes

    [McpServerTool(Name = "set_probe_paused", Title = "Pause or resume a probe", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Pause a probe (enabled: false in the Gatus file) or resume it (id from list_probes).")]
    [McpMirror(typeof(SondesController), nameof(SondesController.SetPausedAsync))]
    public Task<string> SetProbePausedAsync([Description("Probe id.")] [Range(1, int.MaxValue)] int id,
        [Description("True: pause; false: resume.")] bool paused, CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(F(paused ? Messages.Mcp_EcrReglages_ProbePaused : Messages.Mcp_EcrReglages_ProbeResumed, id),
            InfraMcpRules.Describe(await probes.SetPausedAsync(id, paused, gate.User, ct), Shown, true)), ct);

    [McpServerTool(Name = "set_probe_vm_paused", Title = "Pause or resume the probes of a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Pause or resume every probe of a VM (one Gatus file for all the datacenters).")]
    [McpMirror(typeof(SondesController), nameof(SondesController.SetVmPausedAsync))]
    public Task<string> SetProbeVmPausedAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("True: pause; false: resume.")] bool paused, CancellationToken ct = default) =>
        DatacenterWriteAsync(datacenter, async dc => InfraMcpRules.Done(F(paused ? Messages.Mcp_EcrReglages_ProbeVmPaused : Messages.Mcp_EcrReglages_ProbeVmResumed, vmId),
            InfraMcpRules.Describe(await probes.SetVmPausedAsync(dc.Id, vmId, paused, gate.User, ct), Shown, true)), ct);

    [McpServerTool(Name = "set_probe_alerts", Title = "Set the probe alerts of a client", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Where the alerts of a client's probes go: Teams, mail address, webhook (secrets stay on the Gatus side). What is left out is kept.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.SetAlertsAsync))]
    public Task<string> SetProbeAlertsAsync([Description("Client code.")] [Required] [MaxLength(64)] string clientCode,
        [Description("Alert to Teams. Omit to keep it.")] bool? teams = null,
        [Description("Alert mail address; empty text: no mail. Omit to keep it.")] [MaxLength(320)] string? emailTo = null,
        [Description("Alert to the webhook. Omit to keep it.")] bool? webhook = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var code = clientCode.Trim();
            var current = (await probes.GetAlertsAsync(ct)).FirstOrDefault(a => string.Equals(a.ClientCode, code, StringComparison.OrdinalIgnoreCase))
                          ?? new ProbeClientAlerts { ClientCode = code };
            var saved = await probes.SetAlertsAsync(current with
            {
                Teams = teams ?? current.Teams, Webhook = webhook ?? current.Webhook, EmailTo = emailTo is null ? current.EmailTo : emailTo.Trim()
            }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_ProbeAlerts, saved.ClientCode), InfraMcpRules.Describe(saved, Shown));
        }, ct);

    [McpServerTool(Name = "write_probe_config", Title = "Write the Gatus probe file", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Write the generated probe file on the Docker host set in the Gatus integration, replacing the previous one. Refused when no place is set.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.WriteConfigAsync))]
    public Task<string> WriteProbeConfigAsync(CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var written = await probes.WriteConfigAsync(gate.User, ct);
            return InfraMcpRules.Done(Messages.Mcp_EcrReglages_ProbeConfig, InfraMcpRules.Describe(written, Shown, true, Yaml()));
        }, ct);

    [McpServerTool(Name = "migrate_probe", Title = "Move Uptime Kuma probes to Gatus", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Write the chosen Uptime Kuma probes into Gatus (see preview_probe_migration), each written 'monitorId:clientCode'. Uptime Kuma is not changed.")]
    [McpMirror(typeof(SondesController), nameof(SondesController.MigrateAsync))]
    public Task<string> MigrateProbeAsync([Description("Probes to move, e.g. ['12:acme', '15:acme'].")] [Required] [MinLength(1)] [MaxLength(200)] string[] items,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var (list, error) = InfraMcpRules.ProbeMigrationItems(items);
            var count = await probes.MigrateAsync(new ProbeMigrationRequest { Items = list ?? throw new McpException(error!) }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_ProbeMigrated, count));
        }, ct);

    // ------------------------------------------------------------------ corbeille

    [McpServerTool(Name = "restore_trash", Title = "Restore a deleted item", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Put an item of the trash back in place (id from list_trash), under another name if its own is taken; says what changed meanwhile.")]
    [McpMirror(typeof(TrashController), nameof(TrashController.RestoreAsync))]
    public Task<string> RestoreTrashAsync([Description("Trash item id.")] [Range(1, long.MaxValue)] long id, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var restored = await trash.RestoreAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_TrashRestored, restored.Name), InfraMcpRules.Describe(restored, Shown));
        }, ct);

    [McpServerTool(Name = "erase_trash", Title = "Erase a deleted item for good", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Erase one item of the trash for good (id from list_trash); it cannot be restored. Ask the user to type the item name and pass it as confirmName.")]
    [McpMirror(typeof(TrashController), nameof(TrashController.EraseAsync))]
    public Task<string> EraseTrashAsync([Description("Trash item id.")] [Range(1, long.MaxValue)] long id,
        [Description(Typed)] [Required] [MaxLength(256)] string confirmName, CancellationToken ct = default)
    {
        var name = "";
        return WriteAsync(async () =>
        {
            await trash.EraseAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_TrashErased, name));
        }, ct, async () =>
        {
            var item = (await trash.ListAsync(gate.User, ct)).FirstOrDefault(i => i.Id == id) ?? throw ApiException.NotFound(Messages.Trash_Error_NotFound);
            name = item.Name;
            return InfraMcpRules.ConfirmsObject(confirmName, item.Name);
        });
    }

    [McpServerTool(Name = "empty_trash", Title = "Empty the trash", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Erase for good everything of the trash that I can see. Call first without previewId to list the items and get a previewId; call again with it to erase them.")]
    [McpMirror(typeof(TrashController), nameof(TrashController.EmptyAsync))]
    public Task<string> EmptyTrashAsync([Description("previewId of the preview just shown, once the user agreed.")] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var items = await trash.ListAsync(gate.User, ct);
            if (string.IsNullOrWhiteSpace(previewId) || !McpPreviewRules.Check(InfraMcpRules.TrashPreviewId(items), previewId))
                return (string.IsNullOrWhiteSpace(previewId) ? "" : Messages.Mcp_EcrReglages_PreviewChanged + Environment.NewLine) + InfraMcpRules.TrashPreview(items, Shown);
            McpPreviewRules.StartCurrent();
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_TrashEmptied, await trash.EmptyAsync(gate.User, ct, items.Max(i => (long?)i.Id) ?? 0)));
        }, ct);

    // ------------------------------------------------------------------ webhooks

    [McpServerTool(Name = "add_webhook", Title = "Add a webhook", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Declare an outgoing webhook (Integrations). The address and the secret are stored encrypted and never given back: only the host and 'set' show.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.AddAsync))]
    public Task<string> AddWebhookAsync([Description("Webhook name.")] [Required] [MaxLength(WebhookNameMax)] string name,
        [Description(FormatHelp)] [AllowedValues(nameof(WebhookFormat.Json), nameof(WebhookFormat.Slack), nameof(WebhookFormat.Mattermost), nameof(WebhookFormat.GitLabTrigger))]
        string format,
        [Description(UrlHelp)] [Required] [MaxLength(1000)] string url,
        [Description(SecretHelp)] [MaxLength(256)] string? secret = null,
        [Description("Switched on.")] bool enabled = true, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var saved = await webhooks.SaveAsync(null, Request(name, format, url, secret, false, enabled), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_Webhook, saved.Name), InfraMcpRules.Describe(saved, Shown, true));
        }, ct);

    [McpServerTool(Name = "update_webhook", Title = "Change a webhook", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a webhook (id from list_webhooks); what is left out is kept, address and secret included. dropSignature stops signing the messages.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.UpdateAsync))]
    public Task<string> UpdateWebhookAsync([Description("Webhook id.")] [Required] [MaxLength(64)] string id,
        [Description("Webhook name. Omit to keep it.")] [MaxLength(WebhookNameMax)] string? name = null,
        [Description(FormatHelp + " Omit to keep it.")] [AllowedValues(nameof(WebhookFormat.Json), nameof(WebhookFormat.Slack), nameof(WebhookFormat.Mattermost), nameof(WebhookFormat.GitLabTrigger))]
        string? format = null,
        [Description("New address. Omit to keep the saved one. Never logged, never returned.")] [MaxLength(1000)] string? url = null,
        [Description("New secret. Omit to keep the saved one. Never logged, never returned.")] [MaxLength(256)] string? secret = null,
        [Description("True: stop signing the messages (the saved signing key is removed).")] bool dropSignature = false,
        [Description("Switched on. Omit to keep it.")] bool? enabled = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var current = await CurrentAsync(id, ct);
            var saved = await webhooks.SaveAsync(current.Id, Request(name ?? current.Name, format ?? current.Format.ToString(), url, secret, dropSignature, enabled ?? current.Enabled),
                gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_Webhook, saved.Name), InfraMcpRules.Describe(saved, Shown, true));
        }, ct);

    [McpServerTool(Name = "delete_webhook", Title = "Delete a webhook", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a webhook (id from list_webhooks); it leaves the notification rules. Ask the user to type the webhook name and pass it as confirmName.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.DeleteAsync))]
    public Task<string> DeleteWebhookAsync([Description("Webhook id.")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(WebhookNameMax)] string confirmName, CancellationToken ct = default)
    {
        var name = "";
        return WriteAsync(async () =>
        {
            await webhooks.DeleteAsync(id.Trim(), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrReglages_WebhookDeleted, name));
        }, ct, async () =>
        {
            name = (await CurrentAsync(id, ct)).Name;
            return InfraMcpRules.ConfirmsObject(confirmName, name);
        });
    }

    [McpServerTool(Name = "test_webhook_new", Title = "Test a new webhook", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Send a test message to a webhook not saved yet, with the values given (like the form's test button). Says whether it was delivered.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.TestNewAsync))]
    public Task<string> TestWebhookNewAsync([Description("Webhook name.")] [Required] [MaxLength(WebhookNameMax)] string name,
        [Description(FormatHelp)] [AllowedValues(nameof(WebhookFormat.Json), nameof(WebhookFormat.Slack), nameof(WebhookFormat.Mattermost), nameof(WebhookFormat.GitLabTrigger))]
        string format,
        [Description(UrlHelp)] [Required] [MaxLength(1000)] string url,
        [Description(SecretHelp)] [MaxLength(256)] string? secret = null, CancellationToken ct = default) =>
        WriteAsync(async () => TestText(await webhooks.TestAsync(null, Request(name, format, url, secret, false, true), gate.User, ct)), ct);

    [McpServerTool(Name = "test_webhook", Title = "Test a saved webhook", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Send a test message to a saved webhook (id from list_webhooks); an address or secret given replaces the saved one for this test only.")]
    [McpMirror(typeof(WebhooksController), nameof(WebhooksController.TestAsync))]
    public Task<string> TestWebhookAsync([Description("Webhook id.")] [Required] [MaxLength(64)] string id,
        [Description("Address to test instead of the saved one. Never logged, never returned.")] [MaxLength(1000)] string? url = null,
        [Description("Secret to test instead of the saved one. Never logged, never returned.")] [MaxLength(256)] string? secret = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var current = await CurrentAsync(id, ct);
            return TestText(await webhooks.TestAsync(current.Id, Request(current.Name, current.Format.ToString(), url, secret, false, current.Enabled), gate.User, ct));
        }, ct);

    // ------------------------------------------------------------------ my SSH keys

    [McpServerTool(Name = "list_my_ssh_key", Title = "List my SSH keys", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("My own SSH public keys (Labo): id, type, fingerprint, public line and date added.")]
    [McpMirror(typeof(MySshKeysController), nameof(MySshKeysController.ListAsync))]
    public Task<string> ListMySshKeyAsync([Description("Maximum number of lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.ListKeysAsync(gate.User.Id, ct), InfraMcpRules.Limit(limit)), ct);

    // Adding or removing an SSH key: closed to API/MCP keys ([NotByToken] of MySshKeysController), no tool.

    // ------------------------------------------------------------------ commun

    private const int WebhookNameMax = WebhookValidator.NameMax;

    /// <summary>Request of a webhook: an empty address and secret keep the saved ones (service), never copied elsewhere.</summary>
    private static WebhookRequest Request(string name, string format, string? url, string? secret, bool clearSecret, bool enabled) => new()
    {
        Name = name.Trim(), Format = Enum.Parse<WebhookFormat>(format), Url = url, Secret = secret, ClearSecret = clearSecret, Enabled = enabled
    };

    /// <summary>Saved webhook, by its identifier; unknown: 404, refusal traced by the tool.</summary>
    private async Task<WebhookDto> CurrentAsync(string id, CancellationToken ct) =>
        (await webhooks.GetAllAsync(ct)).FirstOrDefault(w => string.Equals(w.Id, id.Trim(), StringComparison.Ordinal)) ?? throw ApiException.NotFound(Messages.Error_Webhook_NotFound);

    /// <summary>Outcome of a test: successful or not, the message and the delivery reference; the technical detail (which may quote the address) does not come out.</summary>
    private static string TestText(IntegrationTestResult result) => InfraMcpRules.Describe(result, Shown, true, Technical());

    [GeneratedRegex("^Yaml$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Yaml();

    /// <summary>
    ///     Checks of the mirrored action (server open, roles, function, token, rate limit: refusals audited), retyped name checked before any call,
    ///     then the screen's service; its refusal (right, unknown object) is traced under "MCP outil" like those of the gate.
    /// </summary>
    private Task<string> WriteAsync(Func<Task<string>> act, CancellationToken ct, Func<Task<bool>>? confirmed = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
            return await TracedAsync(tool, confirmed, act);
        });

    /// <summary>Reading of my own data (my SSH keys): the gate, like a write but at the rate limit of a read, then the screen's service.</summary>
    private Task<string> ReadAsync(Func<Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var mirror = McpMirrors.Of(GetType(), method);
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(mirror, new McpTarget(""), tool, mirror.RateLimit is "strict" or "bulk", ct);
            return await TracedAsync(tool, null, read);
        });

    /// <summary>Write on a visible datacenter: the datacenter resolved first (outside the scope: refusal traced), then as <see cref="WriteAsync" />.</summary>
    private Task<string> DatacenterWriteAsync(string datacenter, Func<DatacenterDto, Task<string>> act, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            return await TracedAsync(tool, null, () => act(dc));
        });

    private async Task<string> TracedAsync(string tool, Func<Task<bool>>? confirmed, Func<Task<string>> act)
    {
        try
        {
            if (confirmed is not null && !await confirmed())
                throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        {
            throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
        }
    }

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
