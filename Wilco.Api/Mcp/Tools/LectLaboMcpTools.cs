using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: Lab": VM names, pool, capacity, job of an environment, and the administration side (settings,
///     datacenters, storages, Guacamole groups, access to templates, quotas, all environments, extension requests). Reads
///     only: each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same lab
///     service, with the rights of the token's person. A VM's password is never returned.
/// </summary>
[McpServerToolType]
// Reading the inventory also opens the class; the roles of each tool are those of its action, refused and traced
// by the gate (InfraMcpGate.CheckAsync) instead of a silent refusal from the SDK.
[Authorize(Roles = $"{UserRoles.ReadInventory},{UserRoles.UseLabo},{UserRoles.ManageLabo},{UserRoles.ApproveLaboExtensions}")]
internal sealed class LectLaboMcpTools(
    InfraMcpGate gate,
    ILaboService labo,
    IAccessContext access,
    IRoleCatalog roles,
    ILogger<LectLaboMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string EnvironmentHelp = "Environment name or id (see list_environments).";

    private EffectiveAccessDto Access => access.Required();

    [McpServerTool(Name = "get_lab_vm_names", Title = "Preview the VM names of a lab environment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The real VM names a new lab environment would get (names already taken included). Empty when the environment name is invalid. Nothing is created.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.GetVmNamesAsync))]
    public Task<string> GetLabVmNamesAsync([Description("Environment name.")] [Required] [MaxLength(64)] string name,
        [Description("Number of VMs (1 for a template).")] [Range(1, 50)] int count = 1,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.PreviewVmNamesAsync(name, count, Gate.User, Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_pool", Title = "Get the VMs of the lab pool", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("VMs of the lab Proxmox pool: mine first, those of others read only (no VM id, except for a lab admin), and the shared VMs set by hand.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.GetPoolAsync))]
    public Task<string> GetLabPoolAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.LaboPoolText(await labo.GetPoolAsync(Gate.User, Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_capacity", Title = "Get the lab capacity", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Capacity of the cluster and of the lab, and the ceilings of the safeguards. Empty when the lab is not set up.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.GetCapacityAsync))]
    public Task<string> GetLabCapacityAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetCapacityAsync(Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_credentials", Title = "Get the account of a lab VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Administrator account of a VM of one of my lab environments. The password is never returned, it is read in the application. Audited like the screen.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.GetCredentialsAsync))]
    public Task<string> GetLabCredentialsAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("VM number in the environment.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.LaboCredentials(await labo.GetCredentialsAsync(await LaboMcpResolver.IdAsync(labo, Gate.User, Access, environment, ct), vmId, Gate.User, Access, ct)), ct);

    [McpServerTool(Name = "get_lab_job", Title = "Get the last job of a lab environment", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last job of a lab environment (mine, or any for a lab admin): state, steps, error. Empty when it has none.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.GetJobAsync))]
    public Task<string> GetLabJobAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.LaboJobText(await labo.GetJobAsync(await LaboMcpResolver.IdAsync(labo, Gate.User, Access, environment, ct), Gate.User, Access, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_settings", Title = "Get the lab settings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lab settings: datacenter, pool, storage, bridge, VLANs, shutdown and reset hours, lifetimes, extensions, RAM safeguards, admin account name.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetSettingsAsync))]
    public Task<string> GetLabAdminSettingsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetSettingsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_datacenters", Title = "List the datacenters offered to the lab", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenters offered for the lab: name, protection and the lab environments of each. Readable by who runs the lab, without the right to see the infrastructure.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetDatacentersAsync))]
    public Task<string> GetLabAdminDatacentersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetDatacentersAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_storages", Title = "List the storages usable by the lab", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Storages of a datacenter that accept VM disks (full clones of the lab).")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetStoragesAsync))]
    public Task<string> GetLabAdminStoragesAsync([Description("Datacenter id (see get_lab_admin_datacenters).")] [Required] [MaxLength(64)] string datacenterId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetStoragesAsync(datacenterId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_guacamole_groups", Title = "List the Guacamole groups", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Connection groups read in Guacamole, to pick the one of the lab (RDP in the browser). Error text when Guacamole is not set up or unreachable.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetGuacamoleGroupsAsync))]
    public Task<string> GetLabAdminGuacamoleGroupsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetGuacamoleGroupsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_template_access", Title = "Get the access to the lab templates", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every template of the lab datacenter, the lines 'template to who' (people and groups, or everyone), and the people and groups that can be offered.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetTemplateAccessAsync))]
    public Task<string> GetLabAdminTemplateAccessAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetTemplateAccessAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_admin_quotas", Title = "Get the lab quotas", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lab quota of each role that can use the lab (custom roles included), with the role name; the default quota of the settings while a role has none.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetQuotasAsync))]
    public Task<string> GetLabAdminQuotasAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            // Like the API: the name of each role, the built-in roles first.
            var known = await roles.GetAsync(ct);
            return InfraMcpRules.Describe(InfraMcpRules.LaboQuotasWithRoleNames(await labo.GetQuotasAsync(ct), p => known.GetValueOrDefault(p)?.Name, [.. Profiles.All]),
                InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_lab_admin_environments", Title = "List all the lab environments", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("All the lab environments of all the people: owner, state, expiry, VMs. Passwords are never shown.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.GetEnvironmentsAsync))]
    public Task<string> GetLabAdminEnvironmentsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetAllEnvironmentsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_extension_requests", Title = "List the lab extension requests", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Requests to extend a lab environment beyond the self-service: the pending ones first, then the latest decisions. Needs the right to grant extensions.")]
    [McpMirror(typeof(LaboExtensionRequestsController), nameof(LaboExtensionRequestsController.GetExtensionRequestsAsync))]
    public Task<string> GetLabExtensionRequestsAsync([Description("True: only the pending requests (default false).")] bool pending = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.GetExtensionRequestsAsync(pending, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_lab_extension_count_pending_requests", Title = "Count the pending lab extension requests", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Number of lab extension requests waiting for a decision (the counter of the sidebar).")]
    [McpMirror(typeof(LaboExtensionRequestsController), nameof(LaboExtensionRequestsController.CountPendingRequestsAsync))]
    public Task<string> GetLabExtensionCountPendingRequestsAsync(CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await labo.CountPendingRequestsAsync(ct), 1), ct);
}
