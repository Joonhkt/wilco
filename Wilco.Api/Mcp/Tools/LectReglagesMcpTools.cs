using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Connectors;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: AI and connectors". Reads only: each tool takes over the checks of an API action
///     (<see cref="McpMirrorAttribute" />) and calls the same service. The AI actions that keep or erase a conversation
///     (explain, retry, rate an action, erase) write: they have no tool here. The variables of a Semaphore task or environment
///     are returned masked (<see cref="InfraMcpRules.MaskVariables" />): never the value of a secret.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectReglagesMcpTools(
    InfraMcpGate gate,
    IAiExplainService ai,
    ILoadAdviceService loadAdvice,
    ISemaphoreClient semaphore,
    IClientCatalog catalog,
    IGuacamoleClient guacamole,
    IUptimeKumaClient uptimeKuma,
    IConnectorReadiness readiness,
    ILogger<LectReglagesMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string ProjectHelp = "Semaphore project number (get_connector_projects).";
    private const string AiNote = " Asks the Claude API with the key set in the settings; nothing is saved.";

    // ------------------------------------------------------------------ IA

    [McpServerTool(Name = "get_ai_status", Title = "Get the state of the AI help", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether the AI help (Explain) is turned on and has a key, and where the key comes from. Never the key itself.")]
    [McpMirror(typeof(AiController), nameof(AiController.GetStatusAsync))]
    public Task<string> GetAiStatusAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ai.GetStatusAsync(ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "list_ai_conversations", Title = "List my AI conversations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("My own AI conversations (Tasks > Conversations), newest first: id, date, subject, kind, target, retries, gesture.")]
    [McpMirror(typeof(AiController), nameof(AiController.ListAsync))]
    public Task<string> ListAiConversationsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ai.ListConversationsAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ai_conversation", Title = "Get one of my AI conversations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One of my AI conversations (id from list_ai_conversations): what was sent (names already masked), the latest explanation, the solutions tried and the gesture outcome.")]
    [McpMirror(typeof(AiController), nameof(AiController.GetAsync))]
    public Task<string> GetAiConversationAsync([Description("Conversation id.")] [Range(1, long.MaxValue)] long id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ai.GetConversationAsync(id, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ai_load_advice", Title = "Ask the AI for load advice", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("AI suggestions per axis from the Load report figures, names masked." + AiNote)]
    [McpMirror(typeof(AiLoadAdviceController), nameof(AiLoadAdviceController.AdviseAsync))]
    public Task<string> GetAiLoadAdviceAsync(
        [Description("Axes to advise on: " + AxesHelp)] [Required] [MinLength(1)] [MaxLength(6)] [AllowedValues("configuration", "cpu", "ram", "storage", "network", "hardware")] string[] axes,
        [Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Only this node. Omit for all.")] [MaxLength(64)] string? node = null,
        [Description("Report period.")] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description("Consolidation.")] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var id = await ResolveOptionalAsync(datacenter, ct);
            var request = new AiLoadAdviceRequest
            {
                Datacenter = id, Node = string.IsNullOrWhiteSpace(node) ? null : node.Trim(), Timeframe = timeframe, Cf = cf,
                Axes = [.. axes.Select(a => Enum.Parse<LoadRecAxis>(a, true)).Distinct()]
            };
            return InfraMcpRules.Describe(await loadAdvice.AdviseAsync(request, Gate.User, ct), InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "get_ai_capacity_advice", Title = "Ask the AI for capacity advice", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("AI opinion on one capacity axis (cpu, ram, storage, iowait) of a cluster, from the Load report." + AiNote)]
    [McpMirror(typeof(AiLoadAdviceController), nameof(AiLoadAdviceController.AdviseCapacityAsync))]
    public Task<string> GetAiCapacityAdviceAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Axis.")] [Required] [AllowedValues("cpu", "ram", "storage", "iowait")] string axis,
        [Description("Report period.")] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [Description("Consolidation.")] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await loadAdvice.AdviseCapacityAsync(
            new AiCapacityAdviceRequest { Datacenter = dc, Timeframe = timeframe, Cf = cf, Axis = Enum.Parse<LoadAxis>(axis, true) }, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "propose_ai_mail_template", Title = "Ask the AI for a backup mail template", ReadOnly = true, Idempotent = false, OpenWorld = true)]
    [Description("HTML template of the backup report mail proposed by the AI from a wish (and optionally the current template). Nothing is saved." + AiNote)]
    [McpMirror(typeof(AiMailTemplateController), nameof(AiMailTemplateController.ProposeAsync))]
    public Task<string> ProposeAiMailTemplateAsync([Description("What the mail should look like.")] [Required] [MaxLength(AiMailTemplateRules.MaxWish)] string wish,
        [Description("Current HTML template to start from. Omit for the default one.")] [MaxLength(AiMailTemplateRules.MaxTemplate)] string? current = null,
        CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ai.ProposeMailTemplateAsync(
            new AiMailTemplateRequest { Wish = wish, Current = string.IsNullOrWhiteSpace(current) ? null : current }, Gate.User, ct), InfraMcpRules.MaxLimit), ct);

    // ------------------------------------------------------------------ connecteurs

    [McpServerTool(Name = "get_connector_projects", Title = "List the Semaphore projects", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Semaphore projects visible with the API token set in the integrations. Fails clearly when Semaphore is not set up or unreachable.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetProjectsAsync))]
    public Task<string> GetConnectorProjectsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await semaphore.GetProjectsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_connector_semaphore_readiness", Title = "Check what Semaphore must hold", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What the application expects from Semaphore: projects, and for the default project the templates and environments counted, with a light per expected name. Nothing is run or changed.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetSemaphoreReadinessAsync))]
    public Task<string> GetConnectorSemaphoreReadinessAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await readiness.GetSemaphoreAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_connector_registry_readiness", Title = "Check the clients registry setup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Setup of the clients registry: names of the 'client datacenters' setting, declared datacenters that carry them, unknown names, and Semaphore set with a project. Nothing is read on Proxmox.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetRegistryReadinessAsync))]
    public Task<string> GetConnectorRegistryReadinessAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await readiness.GetRegistryAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_connector_templates", Title = "List the templates of a Semaphore project", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Templates of a Semaphore project with their survey (the variables asked at launch). Read only.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetTemplatesAsync))]
    public Task<string> GetConnectorTemplatesAsync([Description(ProjectHelp)] [Range(1, int.MaxValue)] int projectId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await semaphore.GetTemplatesAsync(projectId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_connector_environments", Title = "List the environments of a Semaphore project", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Environments of a Semaphore project and their extra variables; the value of a variable that looks like a secret is hidden, and Semaphore secrets are never read.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetEnvironmentsAsync))]
    public Task<string> GetConnectorEnvironmentsAsync([Description(ProjectHelp)] [Range(1, int.MaxValue)] int projectId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var secrets = await SecretNamesAsync(ct);
            var environments = await semaphore.GetEnvironmentsAsync(projectId, ct);
            return InfraMcpRules.Describe(environments.Select(e => InfraMcpRules.Masked(e, secrets)).ToList(), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_connector_tasks", Title = "List the tasks of a Semaphore project", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Latest tasks of a Semaphore project, newest first, optionally of one template: status, dates, who ran it, variables (secret values hidden).")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetTasksAsync))]
    public Task<string> GetConnectorTasksAsync([Description(ProjectHelp)] [Range(1, int.MaxValue)] int projectId,
        [Description("Only this template (get_connector_templates).")] [Range(1, int.MaxValue)] int? templateId = null,
        [Description("Number of tasks (default 100, at most 200).")] [Range(1, IntegrationValidator.MaxSemaphoreTasks)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var count = limit ?? InfraMcpRules.DefaultLimit;
            if (IntegrationValidator.SemaphoreTaskLimit(count) is { } error)
                throw new ModelContextProtocol.McpException(error);
            var tasks = await semaphore.GetTasksAsync(projectId, templateId, count, ct);
            var secrets = await SecretNamesAsync(ct);
            return InfraMcpRules.Describe(tasks.Select(t => InfraMcpRules.Masked(t, secrets)).ToList(), count);
        }, ct);

    [McpServerTool(Name = "get_connector_task", Title = "Get a Semaphore task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One Semaphore task: status, dates, message, who ran it and the variables passed at launch (secret values hidden).")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetTaskAsync))]
    public Task<string> GetConnectorTaskAsync([Description(ProjectHelp)] [Range(1, int.MaxValue)] int projectId,
        [Description("Task number (get_connector_tasks).")] [Range(1, int.MaxValue)] int taskId, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(InfraMcpRules.Masked(await semaphore.GetTaskAsync(projectId, taskId, ct), await SecretNamesAsync(ct)), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_connector_task_output", Title = "Get the log of a Semaphore task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Log of a Semaphore task, line by line with its time; the last lines (default 100, at most 500) when it is longer.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetTaskOutputAsync))]
    public Task<string> GetConnectorTaskOutputAsync([Description(ProjectHelp)] [Range(1, int.MaxValue)] int projectId,
        [Description("Task number (get_connector_tasks).")] [Range(1, int.MaxValue)] int taskId,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.SemaphoreOutput(await semaphore.GetTaskOutputAsync(projectId, taskId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_connector_connections", Title = "List the Guacamole connections", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Guacamole connections visible to the service account, by group then name, with the link that opens each one (no token in it).")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetConnectionsAsync))]
    public Task<string> GetConnectorConnectionsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var links = new List<GuacamoleConnectionLinkDto>();
            foreach (var connection in await guacamole.GetConnectionsAsync(ct))
                links.Add(new GuacamoleConnectionLinkDto { Connection = connection, Url = await guacamole.ClientUrlAsync(connection.Identifier, ct) });
            return InfraMcpRules.Describe(links, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_connector_monitors", Title = "List the Uptime Kuma monitors", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Uptime Kuma monitors of the status pages set up, in page order, with their last state, uptime and ping.")]
    [McpMirror(typeof(ConnectorsController), nameof(ConnectorsController.GetMonitorsAsync))]
    public Task<string> GetConnectorMonitorsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await uptimeKuma.GetMonitorsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    private const string AxesHelp = "configuration, cpu, ram, storage, network, hardware.";

    /// <summary>Secret settings of the client catalog: their values are masked in the returned variables, like the API.</summary>
    private async Task<IReadOnlySet<string>> SecretNamesAsync(CancellationToken ct) =>
        ClientOperationRules.SecretNames((await catalog.GetAllAsync(ct)).SelectMany(o => o.Parameters));

    /// <summary>Optional datacenter of a report: missing, all; given, its id, within the key's scope.</summary>
    private async Task<string?> ResolveOptionalAsync(string? datacenter, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(datacenter))
        {
            await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(GetAiLoadAdviceAsync)), new McpTarget(""), "get_ai_load_advice", true, ct);
            return null;
        }

        var dc = await Gate.DatacenterAsync(datacenter, ct);
        await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(GetAiLoadAdviceAsync)), new McpTarget(dc.Id), "get_ai_load_advice", true, ct);
        return dc.Id;
    }
}
