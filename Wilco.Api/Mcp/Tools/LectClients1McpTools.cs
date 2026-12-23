using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: Clients area": pages, checks, alerts, history, operations, deployment wizard,
///     catalog and groups of the client directory. Reads only: each tool takes over the checks of an API action
///     (<see cref="McpMirrorAttribute" />) and calls the same service with the scope of the token's person (key and object groups included:
///     a client outside this scope is unknown). Names that say a token or an invitation, and the secret values of a task,
///     never come out (<see cref="InfraMcpRules.ClientsText" />).
/// </summary>
[McpServerToolType]
// Reading the inventory also opens the class; the roles of each tool are those of its action, refused and traced
// by the gate (InfraMcpGate.CheckAsync) instead of a silent refusal from the SDK.
[Authorize(Roles = $"{UserRoles.ReadInventory},{UserRoles.UseClients},{UserRoles.ManageRights},{UserRoles.DeployClients},{UserRoles.ManageClientsCatalog}")]
internal sealed class LectClients1McpTools(
    InfraMcpGate gate,
    IClientActionsService actions,
    IClientChecksService checks,
    IClientsService clients,
    IClientsSupportService support,
    IClientOperationsService operations,
    IClientCatalog catalog,
    IClientDirectoryGroups groups,
    IClientDirectoryProvisioner directory,
    IAccessContext access,
    ILogger<LectClients1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string CodeHelp = "Client code, as in the client list (get_client_visible).";
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    private EffectiveAccessDto Access => access.Required();

    [McpServerTool(Name = "get_client_action_lock", Title = "Get the operation running on a client", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Operation running on a client now (restart, shutdown, Semaphore task): title, start, progress, who started it. None when nothing runs. Nothing is changed.")]
    [McpMirror(typeof(ClientActionsController), nameof(ClientActionsController.GetLockAsync))]
    public Task<string> GetClientActionLockAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await actions.GetLockAsync(code.Trim(), Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_check", Title = "Get the checks of a client", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Checks of a client as read in the background: VPN, services, certificate, firewall rules, configuration drift, version, backups, disks, network, maintenance window. Pending until first read.")]
    [McpMirror(typeof(ClientChecksController), nameof(ClientChecksController.GetAsync))]
    public Task<string> GetClientCheckAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await checks.GetAsync(code.Trim(), Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_client_directory_group", Title = "List the linked client directory groups", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Groups of the clients directory linked to a client or a partner with a portal role, the partners that can be chosen, and whether the directory can be read.")]
    [McpMirror(typeof(ClientDirectoryGroupsController), nameof(ClientDirectoryGroupsController.ListAsync))]
    public Task<string> ListClientDirectoryGroupAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await ClientDirectoryGroupsController.ReadAsync(groups, directory, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_directory_group_search", Title = "Search a client directory group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Searches a group of the clients directory by name (2 to 256 characters): id, name, member count and members. Without directory access a pasted group id is returned without name.")]
    [McpMirror(typeof(ClientDirectoryGroupsController), nameof(ClientDirectoryGroupsController.SearchAsync))]
    public Task<string> GetClientDirectoryGroupSearchAsync([Description("Part of the group name, or its id.")] [MaxLength(256)] string? q = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await ClientDirectoryGroupsController.FindGroupsAsync(directory, q, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_client_directory_group", Title = "Preview linking a client directory group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Before linking a directory group to a client or partner: members already in a group linked to another scope. Read only: nothing is linked.")]
    [McpMirror(typeof(ClientDirectoryGroupsController), nameof(ClientDirectoryGroupsController.PreviewAsync))]
    public Task<string> PreviewClientDirectoryGroupAsync([Description("Id of the directory group.")] [Required] [MaxLength(128)] string groupId,
        [Description("Kind of the scope the group would be linked to.")] [Required] [AllowedValues("Client", "Partner")] string scopeType,
        [Description("Code of that client or partner.")] [Required] [MaxLength(64)] string scopeCode,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await ClientDirectoryGroupsController.PreviewLinkAsync(groups, directory,
            new ClientDirectoryLinkRequest { GroupId = groupId.Trim(), ScopeType = Enum.Parse<PortalScopeType>(scopeType), ScopeCode = scopeCode.Trim() }, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_client_operations", Title = "List the operations of a client", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Operations the person can run on a client (label, category, parameters, confirmation) with those unavailable and why, and the recent runs. Nothing is launched.")]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.GetOperationsAsync))]
    public Task<string> ListClientOperationsAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await operations.GetOperationsAsync(code.Trim(), Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_operation_my_runs", Title = "Get my client runs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent client operations started by the token owner: client, operation, status, start and end, parameters (secrets masked). Nothing is changed.")]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.GetMyRunsAsync))]
    public Task<string> GetClientOperationMyRunsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await operations.GetMyRunsAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_operation_run", Title = "Get a client run", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One client operation run: status, who, parameters (secrets masked), then the last lines of its Semaphore output (passwords and tokens masked). Nothing is changed.")]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.GetRunAsync))]
    public Task<string> GetClientOperationRunAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Run number, as listed by list_client_operations.")] [Range(1, long.MaxValue)] long runId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientRunText(await operations.GetRunAsync(code.Trim(), runId, Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_clients_overview", Title = "Get the clients overview", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Clients home page: visible active clients with VMs running over total, alerts, last update, uptime, checks, and the VPN, certificate and Semaphore totals. Failed reads are listed in the notes.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetAccueilAsync))]
    public Task<string> GetClientsOverviewAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetAccueilAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_alerts", Title = "Get the client alerts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Alerts of the visible clients (stopped VMs, backups, checks), oldest first, with the tab of the client page that explains each. Count only is cheaper.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetAlertsAsync))]
    public Task<string> GetClientAlertsAsync([Description("True: only the count, without who stopped each VM.")] bool countOnly = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetAlertsAsync(Access, !countOnly, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_support", Title = "Get the clients support dashboard", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Support dashboard: operations run per day over 14 days (update, other) and daily availability of the clients seen in full.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetSupportAsync))]
    public Task<string> GetClientSupportAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await support.GetAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_visible", Title = "List the visible clients", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Active clients the person can see: code, name, datacenter, pool. The codes to give to the other client tools. Without their state.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetVisibleAsync))]
    public Task<string> GetClientVisibleAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetVisibleAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client", Title = "Get a client", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Client page: header, VMs of its pool (state, node, RAM, CPU, uptime, addresses, last backup), alerts, totals, and what the person may do on it. Nothing is changed.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetAsync))]
    public Task<string> GetClientAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetDetailAsync(code.Trim(), Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_history", Title = "Get the history of a client", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("History of a client, newest first: audit log (page, operations, VMs), Proxmox tasks of its VMs, Semaphore tasks of its environment.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetHistoryAsync))]
    public Task<string> GetClientHistoryAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetHistoryAsync(code.Trim(), Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_arming", Title = "Get the arming of a client datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether the datacenter of a client is armed for the person, armed by default, and until when. A token never arms: only reads the state.")]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.GetArmingAsync))]
    public Task<string> GetClientArmingAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await clients.GetArmingAsync(code.Trim(), Gate.User, Access, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "list_client_catalogs", Title = "List the client operation catalog", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Catalog of the client operations: label, Semaphore template, category, right required, parameters, confirmation, active or not.")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.GetAllAsync))]
    public Task<string> ListClientCatalogsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await catalog.GetAllAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_catalog_templates", Title = "Get the templates of the clients project", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Semaphore templates of the clients project (name, playbook, survey variables) and which catalog operations use each. Nothing is written in Semaphore.")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.GetTemplatesAsync))]
    public Task<string> GetClientCatalogTemplatesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await catalog.GetTemplatesAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_catalog_proposals", Title = "Get the proposed catalog operations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Catalog operations proposed from the Semaphore templates not yet in the catalog, with their parameters. Read only: nothing is imported.")]
    [McpMirror(typeof(ClientsCatalogController), nameof(ClientsCatalogController.GetProposalsAsync))]
    public Task<string> GetClientCatalogProposalsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await catalog.ProposeAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_deploy_setup", Title = "Get the client deployment setup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What the new client wizard needs: deployment rules read from Semaphore (numbering, names, roles, pool), their problems, the operation and datacenter, and the failed deployments.")]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.GetSetupAsync))]
    public Task<string> GetClientDeploySetupAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await operations.GetDeploySetupAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_deploy_plan", Title = "Plan a client deployment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Plan of a new client deployment: computed pool, number slot, VLAN, the VMs with number, name and template, and the collisions found. Read only: nothing is created.")]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.PlanAsync))]
    public Task<string> GetClientDeployPlanAsync([Description("Code of the new client.")] [Required] [MaxLength(64)] string code,
        [Description("Company name of the new client.")] [Required] [MaxLength(200)] string name,
        [Description("Parameters of the deployment operation, one 'name=value' per entry. Never logged, never returned.")] [MaxLength(50)] string[]? values = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default)
    {
        var parsed = InfraMcpRules.ParseClientValues(values, out var problem);
        if (problem is not null)
            return Task.FromResult(problem);
        return ReadAsync(async () => InfraMcpRules.ClientsText(await operations.PlanDeployAsync(
            new ClientDeployRequest { Code = code.Trim(), Name = name.Trim(), Values = parsed }, Access, ct), InfraMcpRules.Limit(limit)), ct);
    }

    [McpServerTool(Name = "get_client_deploy_recovery", Title = "Get the recovery of a failed deployment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of a failed or running client deployment: the client, the last run, attempts, the parameters to retry with (secrets never kept), and why retry or abandon is unavailable.")]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.GetRecoveryAsync))]
    public Task<string> GetClientDeployRecoveryAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await operations.GetDeployRecoveryAsync(code.Trim(), Gate.User, Access, ct), InfraMcpRules.Limit(limit)), ct);
}
