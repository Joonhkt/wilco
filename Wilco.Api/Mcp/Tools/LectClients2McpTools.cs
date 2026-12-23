using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: client and partner registry": registry pages, datacenters and Semaphore environments
///     to reconcile, import previews, partners. Reads only: each tool takes over the checks of an API action (function
///     "Client registry" on all) and calls the same service. Import previews create no page.
/// </summary>
[McpServerToolType]
// Reading the inventory also opens the class; the roles of each tool are those of its action, refused and traced
// by the gate (InfraMcpGate.CheckAsync) instead of a silent refusal from the SDK.
[Authorize(Roles = $"{UserRoles.ReadInventory},{UserRoles.ManageClientsRegistry}")]
internal sealed class LectClients2McpTools(
    InfraMcpGate gate,
    IClientRegistry registry,
    IClientChecksService checks,
    IPartnersService partners,
    ILogger<LectClients2McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "list_client_registry", Title = "List the client registry", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Client registry: code, name, datacenter, pool, Semaphore environment, client product version wanted and installed, contact, maintenance window, active or destroyed, deployment state.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.GetAllAsync))]
    public Task<string> ListClientRegistryAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await ClientsRegistryController.ReadAllAsync(registry, checks, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_registry_datacenters", Title = "List the datacenters of the client registry", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenters a client can be attached to: id, name and protection (test or production).")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.GetDatacentersAsync))]
    public Task<string> GetClientRegistryDatacentersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await registry.GetDatacentersAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_client_registry_semaphore_environments", Title = "List the Semaphore environments for clients", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Semaphore environments of the clients project a client can be linked to (id, name), whether Semaphore is configured, and the error if it cannot be read.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.GetSemaphoreEnvironmentsAsync))]
    public Task<string> GetClientRegistrySemaphoreEnvironmentsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await registry.GetSemaphoreChoicesAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_client_registry_import", Title = "Preview the import of clients from a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Pools of a datacenter matched with Semaphore environments: new, known, empty, excluded or invalid, with code, name, VM count and reason. Read only: no client is created.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.PreviewImportAsync))]
    public Task<string> PreviewClientRegistryImportAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.ClientsText(await registry.PreviewImportAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_client_registry_semaphore_import", Title = "Preview the import of clients from Semaphore", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Semaphore environments that could become client records: new, known or invalid, with code, name, product version and reason. Read only: no client is created.")]
    [McpMirror(typeof(ClientsRegistryController), nameof(ClientsRegistryController.PreviewSemaphoreImportAsync))]
    public Task<string> PreviewClientRegistrySemaphoreImportAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await registry.PreviewSemaphoreImportAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_partners", Title = "List the partners", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Partners with their datacenter, pool of their own servers and the codes of their clients, by name.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.GetAllAsync))]
    public Task<string> ListPartnersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await partners.GetAllAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_partner", Title = "Get a partner", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("A partner: totals, its clients (servers, environments, alerts) and its own servers with environment and role.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.GetAsync))]
    public Task<string> GetPartnerAsync([Description("Partner code, as in list_partners.")] [Required] [MaxLength(64)] string code,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ClientsText(await partners.GetDetailAsync(code.Trim(), ct), InfraMcpRules.Limit(limit)), ct);
}
