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
///     MCP tools "Reads: Infrastructure": ready templates, replication, reverse proxies, VM services and web links.
///     Each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service; only the
///     detection of services launches a read job, without changing anything in the VMs.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectInfra2McpTools(
    InfraMcpGate gate,
    IReadyTemplateService templates,
    IGuestOperationsService guests,
    IReverseProxyService proxies,
    IGuestServicesService services,
    IServicesDetectionService detection,
    IWebLinksService webLinks,
    ILogger<LectInfra2McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "get_ready_template_options", Title = "Get the ready template choices", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Choices for a ready template on a datacenter: official images, VMs, Windows ISOs, nodes, storages with space, snippet storage and the free VMID.")]
    [McpMirror(typeof(ReadyTemplatesController), nameof(ReadyTemplatesController.OptionsAsync))]
    public Task<string> GetReadyTemplateOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.ReadyTemplateOptions(await templates.GetOptionsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_replication_jobs", Title = "List the replication jobs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Replication jobs of a datacenter: id, VM, source and target, status, schedule, last and next sync, failures and error.")]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.GetAsync))]
    public Task<string> ListReplicationJobsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Replication(await guests.GetReplicationJobsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_replication_log", Title = "Get a replication log", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Log of the last run of one replication job (id such as 101-0, from list_replication_jobs): the last lines.")]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.LogAsync))]
    public Task<string> GetReplicationLogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Job id, e.g. 101-0.")] [Required] [MaxLength(64)] string id,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var log = await guests.GetReplicationLogAsync(dc, id.Trim(), ct);
            var job = (await guests.GetReplicationJobsAsync(dc, ct)).Jobs.FirstOrDefault(j => j.Id == id.Trim());
            return InfraMcpRules.ReplicationLog(id.Trim(), job, log, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_reverse_proxies", Title = "Get the reverse proxies", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Each reverse proxy (Traefik, HAProxy) and its sites (name to IP:port): read state, domains, open ports; 'refresh' reads them all again. Also the application public key.")]
    [McpMirror(typeof(ReverseProxiesController), nameof(ReverseProxiesController.GetAsync))]
    public Task<string> GetReverseProxiesAsync([Description("Read all the proxies again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ReverseProxyPage(await proxies.GetPageAsync(refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_reverse_proxy_config", Title = "Get the reverse proxy settings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Reverse proxies declared in Integrations, without reading them: kind, address, account, whether a password is set (never shown), note.")]
    [McpMirror(typeof(ReverseProxyConfigController), nameof(ReverseProxyConfigController.GetConfigAsync))]
    public Task<string> GetReverseProxyConfigAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Lines(await proxies.GetAllAsync(ct), InfraMcpRules.ReverseProxy, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_services", Title = "List the services of the VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Services (ports) seen in the VMs I can see, per datacenter and VM, new and gone ones of a period (default: the 'new or gone' delay, at most 366 days back).")]
    [McpMirror(typeof(ServicesController), nameof(ServicesController.GetAllAsync))]
    public Task<string> ListServicesAsync([Description("Start of the period, ISO date (e.g. 2026-11-01). Omit for the default delay.")] DateTimeOffset? from = null,
        [Description("End of the period, ISO date. Omit for now.")] DateTimeOffset? to = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.DatacenterServicesAll(await services.GetAllAsync(from, to, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_services_progress", Title = "Get the services reading progress", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Progress of the background reading of the services of the VMs: running or not, VMs read out of the total.")]
    [McpMirror(typeof(ServicesController), nameof(ServicesController.GetProgress))]
    public Task<string> GetServicesProgressAsync(CancellationToken ct = default) =>
        ReadAsync(() => Task.FromResult(InfraMcpRules.ServicesProgress(services.Progress)), ct);

    [McpServerTool(Name = "detect_services", Title = "Start the services detection", ReadOnly = true, Idempotent = false, OpenWorld = false)]
    [Description("Start now the reading of the services of all the VMs, in the background (same pass as the 24 h one). Read only: nothing changes in the VMs. Follow it with get_services_progress.")]
    [McpMirror(typeof(ServicesController), nameof(ServicesController.DetectAsync))]
    public Task<string> DetectServicesAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.ServicesDetectStarted(await detection.StartAsync(Gate.User, ct)), ct);

    [McpServerTool(Name = "list_datacenter_services", Title = "List the services of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Services (ports) seen in the VMs of one datacenter, one line per VM, and the stopped VMs; empty until the background reading has passed.")]
    [McpMirror(typeof(ServicesController), nameof(ServicesController.GetDatacenterAsync))]
    public Task<string> ListDatacenterServicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.DatacenterServices(await services.GetDatacenterAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_web_links", Title = "List the web links", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Web links to the Proxmox VE and PBS interfaces of the datacenters and PBS servers I can see (nodes with their IP, datastores), kept by the application: nothing is read from Proxmox.")]
    [McpMirror(typeof(WebLinksController), nameof(WebLinksController.GetAllAsync))]
    public Task<string> ListWebLinksAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Lines(await webLinks.GetAsync(Gate.User, ct), InfraMcpRules.WebLinks, InfraMcpRules.Limit(limit)), ct);
}
