using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Infrastructure reads through the MCP server: datacenters, nodes, VMs, a VM's page, health, tasks, backups,
///     vulnerabilities. Each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />: roles, function, scope) and
///     calls the same service; nothing is modified, no arming.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class InfraMcpTools(
    InfraMcpGate gate,
    IDatacenterService datacenters,
    IInventoryService inventory,
    IGuestOperationsService guests,
    INodeSpecsCache nodeSpecs,
    IClusterConfigService config,
    IHealthService health,
    ITaskQueryService tasks,
    IBackupsReportService backups,
    IVulnerabilityService vulnerabilities,
    IGuestPackagesService packages,
    TimeProvider time,
    INewVmService newVms,
    INetworkService network,
    IAccessContext access,
    IAccessResolver resolver,
    ISettingsService settings,
    HealthFixRegistry fixes,
    ILogger<InfraMcpTools> logger)
{
    internal const string DatacenterHelp = "Datacenter id, name or number (list_datacenters).";
    internal const string VmIdHelp = "VMID (see list_guests).";
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "list_datacenters", Title = "List datacenters", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List the Proxmox datacenters I can see: id, number, and protection. 'production': changes need the user to allow them by " +
                 "clicking a link (the tool returns it); 'test': changes are done directly.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetAllAsync))]
    public Task<string> ListDatacentersAsync(CancellationToken ct) =>
        ReadAsync(null, async () => InfraMcpRules.Lines(await datacenters.GetAllAsync(gate.User, ct), InfraMcpRules.Datacenter, InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "list_nodes", Title = "List nodes", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Proxmox nodes I can see: status, VM count, CPU and RAM use, maintenance; then per node CPU (model, cores, frequency), RAM (type, speed, DIMMs) and disks. Datacenter filter.")]
    [McpMirror(typeof(DashboardController), nameof(DashboardController.GetAsync))]
    public Task<string> ListNodesAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        CancellationToken ct = default) =>
        ReadAsync(null, async () =>
        {
            var dc = datacenter is { Length: > 0 } ? (await gate.DatacenterAsync(datacenter, ct)).Id : null;
            var dashboard = await inventory.GetDashboardAsync(dc, false, ct);
            var nodes = dashboard.Nodes.OrderBy(n => n.DatacenterName).ThenBy(n => n.Name).ToList();
            // Lines added after each node: CPU, RAM, disks; an offline or unreadable node only has its own line.
            var specs = await NodeSpecsAsync(nodes.Take(InfraMcpRules.MaxLimit), ct);
            return InfraMcpRules.WithUnreachable(
                InfraMcpRules.Lines(nodes, n => InfraMcpRules.Node(n, specs.GetValueOrDefault((n.DatacenterId, n.Name)), InfraMcpRules.MineOf(n, dashboard.Guests)), InfraMcpRules.MaxLimit), dashboard.Datacenters);
        }, ct);

    /// <summary>Hardware of the online nodes, read in parallel (a few nodes at a time); an unreadable node has no entry.</summary>
    private async Task<Dictionary<(string DatacenterId, string Node), NodeHardwareSpecs>> NodeSpecsAsync(IEnumerable<NodeSummary> nodes, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(ApiTokenSettings.McpNodeSpecsParallel)));
        var reads = nodes.Where(n => n.Status == "online").Select(async n =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return ((n.DatacenterId, n.Name), Specs: (NodeHardwareSpecs?)await nodeSpecs.GetAsync(n.DatacenterId, n.Name, ct));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Matériel de {Node} illisible : {Message}", n.Name, ex.Message);
                return ((n.DatacenterId, n.Name), Specs: null);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        return (await Task.WhenAll(reads)).Where(r => r.Specs is not null).ToDictionary(r => r.Item1, r => r.Specs!);
    }

    [McpServerTool(Name = "list_guests", Title = "List VMs and containers", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Inventory: the VMs and LXC containers I can see, one line each (name, VMID, type, status, datacenter, node, vCPU, RAM, known IPs, OS and end of support). " +
                 "Simple filters, all optional.")]
    [McpMirror(typeof(DashboardController), nameof(DashboardController.GetAsync))]
    public Task<string> ListGuestsAsync(
        [Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description("Node name.")] [MaxLength(64)] string? node = null,
        [Description("'vm', 'lxc' or 'template' (templates are hidden otherwise).")] [AllowedValues("vm", "lxc", "template")] string? type = null,
        [Description("Proxmox status: 'running', 'stopped' or 'paused'.")] [AllowedValues("running", "stopped", "paused")] string? status = null,
        [Description("Words in the name, a tag, an IP address (whole or part, e.g. 172.22.30.77 or 110.112), or the exact VMID.")] [MaxLength(64)]
        string? search = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        [Description("Proxmox pool name.")] [MaxLength(64)] string? pool = null,
        [Description("OS family as on the Inventory (Debian, Ubuntu, Windows Server...) or 'out-of-support' (end of support passed).")] [MaxLength(64)]
        string? os = null,
        CancellationToken ct = default) =>
        ReadAsync(null, async () =>
        {
            var dc = datacenter is { Length: > 0 } ? (await gate.DatacenterAsync(datacenter, ct)).Id : null;
            var dashboard = await inventory.GetDashboardAsync(dc, false, ct);
            var all = dashboard.Guests;
            // Addresses from the last reading of the Network report (like the screen's search), within the person's scope.
            var ips = new Dictionary<(string DatacenterId, int VmId), IReadOnlyList<string>>();
            foreach (var id in all.Select(g => g.DatacenterId).Distinct(StringComparer.Ordinal))
            {
                foreach (var read in await network.GetGuestIpsAsync(id, ct))
                    ips[(id, read.VmId)] = read.Ips;
            }

            var found = InfraMcpRules.FilterGuests(all, node, type, status, search, ips, pool, os);
            return InfraMcpRules.WithUnreachable(InfraMcpRules.Lines(found, g => InfraMcpRules.Guest(g, InfraMcpRules.IpsOf(ips, g)), InfraMcpRules.Limit(limit)),
                dashboard.Datacenters);
        }, ct);

    [McpServerTool(Name = "get_guest", Title = "Get a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Sheet of one VM or container: status, resources, disks, network and IPs, HA, lock, backup job (or why none), pending config, possible power actions; then CPU, ballooning, tags.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetAsync))]
    public Task<string> GetGuestAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
        {
            // Addresses read by the QEMU agent, like the page (otherwise only those of the configuration: "IP : —" for a VM on DHCP).
            var detail = await guests.GetDetailAsync(dc, vmId, true, ct);
            GuestPlan? plan = null;
            string? error = null;
            // Scheduled backups: read by whoever reads the whole datacenter (like the page), otherwise "unreadable", never "none".
            if (access.Scope(Capabilities.Infrastructure).CoversDatacenter(dc))
            {
                var jobs = await config.GetBackupJobsAsync(dc, ct);
                if (jobs.Error is null)
                    plan = BackupCoverageRules.ForGuest(detail.Summary, jobs.Jobs, jobs.PbsNames, jobs.SkippedPrefixes);
                else
                    error = jobs.Error;
            }

            // Lines added at the end of the page: CPU, memory, disk details, tags, HA, affinity.
            var facts = await guests.GetSheetFactsAsync(dc, vmId, ct);
            return InfraMcpRules.Sheet(detail, plan, error, facts);
        }, ct);

    [McpServerTool(Name = "get_health", Title = "Get health", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Health page items to look at (critical first), from the last check, each with target, check and subject; 'gesture available': diagnose then fix_health_point. Datacenter filter.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.GetAsync))]
    public Task<string> GetHealthAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(null, async () =>
        {
            var name = datacenter is { Length: > 0 } ? (await gate.DatacenterAsync(datacenter, ct)).Name : null;
            return InfraMcpRules.Health(await health.GetReportAsync(gate.User, false, ct), name, InfraMcpRules.Limit(limit),
                check => fixes.Find(check) is { IsExisting: false });
        }, ct);

    [McpServerTool(Name = "why_hidden", Title = "Why is a tool hidden", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Why a tool is missing or refused: key narrowed or read-only, separate 'commands' right, domain right of the key, or the owner's function. Give the tool name.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetAllAsync))]
    public Task<string> WhyHiddenAsync([Description("Tool name, e.g. run_guest_command.")] [Required] [MaxLength(64)] string tool, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, () => gate.WhyHiddenAsync(tool, ct));

    [McpServerTool(Name = "describe_key", Title = "Describe this key", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What this API/MCP key can do: its rights, where it acts (all its owner's rights or only its object groups), what is closed to it, each function kept. Read-only.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.GetAllAsync))]
    public Task<string> DescribeKeyAsync(CancellationToken ct) =>
        ReadAsync(null, async () =>
        {
            var key = gate.Key;
            IReadOnlyList<(string Id, string? Name)>? groups = null;
            if (key?.Groups() is { } ids)
            {
                var known = await resolver.ObjectGroupsAsync(ct);
                groups = [.. ids.Select(id => (id, known.TryGetValue(id, out var g) ? g.Name : null))];
            }

            return InfraMcpRules.Key(key?.Scope, groups, access.Current?.Grants ?? []);
        }, ct);

    [McpServerTool(Name = "list_tasks", Title = "List recent tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent Proxmox tasks (running and finished, newest first) with their UPID and operation number. Optional datacenter filter. " +
                 "For one VM, use list_guest_tasks.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetRecentAsync))]
    public Task<string> ListTasksAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(null, async () =>
        {
            var dc = datacenter is { Length: > 0 } ? (await gate.DatacenterAsync(datacenter, ct)).Id : null;
            return InfraMcpRules.Lines(await tasks.GetRecentAsync(dc, ct), InfraMcpRules.Task, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "list_guest_tasks", Title = "List the tasks of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tasks of one VM or container (newest first, before a migration included), with UPID and operation number: use it to follow " +
                 "an action started by another tool.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetGuestPageAsync))]
    public Task<string> ListGuestTasksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
        {
            // wilco tasks without a name ("Ajouter une carte réseau 142078"): the name of the VM, like the audit.
            var name = (await inventory.FindGuestAsync(dc, vmId, ct)).Guest.Name;
            var id = vmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var page = await tasks.GetGuestPageAsync(dc, vmId, null, ct);
            return InfraMcpRules.Lines([.. page.Tasks.Select(t => t.TargetName is null && t.TargetId == id ? t with { TargetName = name } : t)], InfraMcpRules.Task,
                InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_task_log", Title = "Get the log of a task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Log of one Proxmox task (UPID from list_tasks or list_guest_tasks): its state, exit status and last lines, e.g. to tell " +
                 "why a backup failed.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetLogAsync))]
    public Task<string> GetTaskLogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Task UPID (UPID:node:…), from list_tasks or list_guest_tasks.")] [Required] [MaxLength(256)] string upid,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.TaskLog(upid.Trim(), await tasks.GetLogAsync(dc, upid.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "wait_task", Title = "Wait for a task to end", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Wait for a Proxmox task (UPID) to end, then give its state, exit status and last lines. 'seconds' shortens the wait (setting by default); still running, call again.")]
    [McpMirror(typeof(TasksController), nameof(TasksController.GetLogAsync))]
    public Task<string> WaitTaskAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Task UPID (UPID:node:…), as returned by the action that started it.")] [Required] [MaxLength(256)] string upid,
        [Description("Seconds to wait at most (default and cap: the setting).")] [Range(0, 600)] int? seconds = null,
        [Description("Last log lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var id = upid.Trim();
            var cap = settings.GetInteger(ApiTokenSettings.McpWaitSeconds);
            var waited = (int)Math.Clamp(seconds ?? cap, 0, cap);
            TaskLogDto? log = null;
            var finished = await McpWait.UntilDoneAsync(async () =>
            {
                log = await tasks.GetLogAsync(dc, id, ct);
                return log.State == TaskState.Running;
            }, time, TimeSpan.FromSeconds(waited), TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ApiTokenSettings.McpPollSeconds))), ct);
            return InfraMcpRules.TaskWait(id, log!, InfraMcpRules.Limit(limit), finished, waited);
        }, ct);

    [McpServerTool(Name = "get_guest_updates", Title = "Get the pending updates of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Pending updates of one VM or container: count, security ones, reboot required and why, whether update_guest_packages can run or what blocks it. Nothing is started.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.GetStateAsync))]
    public Task<string> GetGuestUpdatesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestUpdates(await packages.GetStateAsync(dc, vmId, ct)), ct);

    [McpServerTool(Name = "get_guest_audit", Title = "Get the audit log of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Latest audit lines of one VM or container, newest first: time, person, action, result (failed, refused, cancelled included), detail. Who changed what in the app.")]
    [McpMirror(typeof(AuditController), nameof(AuditController.GetGuestOperationsAsync))]
    public Task<string> GetGuestAuditAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestAudit(await guests.GetGuestOperationsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backups", Title = "Get the backups report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Backups report: protected, late and uncovered VMs, successful runs, late VMs one by one. With a datacenter I read whole, " +
                 "also the VMs in no active backup job.")]
    [McpMirror(typeof(ReportsController), nameof(ReportsController.GetBackupsAsync))]
    public Task<string> GetBackupsAsync([Description(DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(null, async () =>
        {
            var dc = datacenter is { Length: > 0 } ? (await gate.DatacenterAsync(datacenter, ct)).Id : null;
            IReadOnlyList<GuestSummary>? uncovered = null;
            if (dc is not null && access.Scope(Capabilities.Infrastructure).CoversDatacenter(dc) && await config.GetBackupJobsAsync(dc, ct) is { Error: null } jobs)
                uncovered = BackupCoverageRules.Uncovered((await inventory.GetDashboardAsync(dc, false, ct)).Guests.Where(g => g.DatacenterId == dc), jobs.Jobs, jobs.PbsNames, jobs.SkippedPrefixes);
            return InfraMcpRules.Backups(await backups.GetAsync(false, ct), dc, uncovered, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_vulnerabilities", Title = "Get the vulnerabilities report", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Vulnerabilities report of the VMs I can see: risky software (worst first) with its VMs, and VMs that could not be read.")]
    [McpMirror(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.GetReportAsync))]
    public Task<string> GetVulnerabilitiesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        ReadAsync(null, async () => InfraMcpRules.Vulnerabilities(await vulnerabilities.GetReportAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_vulnerabilities", Title = "Get the vulnerabilities of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Vulnerabilities of one VM or container, worst first: software, version, count, worst one, fixed version and the packages for update_guest_packages.")]
    [McpMirror(typeof(GuestSoftwareController), nameof(GuestSoftwareController.GetAsync))]
    public Task<string> GetGuestVulnerabilitiesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestVulnerabilities(await vulnerabilities.GetGuestAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_snapshots", Title = "List the snapshots of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Snapshots of one VM or container (name, date, with RAM or not): names for rollback_snapshot and delete_snapshot.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetSnapshotsAsync))]
    public Task<string> ListSnapshotsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
            InfraMcpRules.Lines(await guests.GetSnapshotsAsync(dc, vmId, ct), InfraMcpRules.Snapshot, InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "list_guest_backups", Title = "List the backups of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Backups of one VM or container (volume id, date, size) and the storages to back up to: volume ids for restore_guest, " +
                 "storages for backup_guest.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetBackupsAsync))]
    public Task<string> ListGuestBackupsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.GuestBackups(await guests.GetBackupsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_backup_jobs", Title = "List the backup jobs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Scheduled backup jobs of a datacenter (id, enabled, schedule, storage, VMs): ids for add_guest_to_backup_job.")]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.GetBackupJobsAsync))]
    public Task<string> ListBackupJobsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var jobs = await config.GetBackupJobsAsync(dc, ct);
            return jobs.Error is { } error
                ? F(Messages.Mcp_Sheet_BackupUnreadable, error)
                : InfraMcpRules.Lines(jobs.Jobs, InfraMcpRules.Job, InfraMcpRules.MaxLimit);
        }, ct);

    [McpServerTool(Name = "get_new_vm_options", Title = "Get the choices for a new VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Choices for create_vm: VNets (suggested IP octet and VMID), bridges, nodes, storages and free space, cloud-init templates, ISOs, container templates, vCPU / RAM / disk limits.")]
    [McpMirror(typeof(NewVmController), nameof(NewVmController.OptionsAsync))]
    public Task<string> GetNewVmOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NewVmOptions(await newVms.GetOptionsAsync(dc, ct)), ct);

    private Task<string> ReadDatacenterAsync(string datacenter, Func<string, Task<string>> read, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), McpMirrors.ToolName(GetType(), method), false, ct);
            return await read(dc.Id);
        });

    private Task<string> ReadGuestAsync(string datacenter, int vmId, Func<string, Task<string>> read, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id, vmId), McpMirrors.ToolName(GetType(), method), false, ct);
            return await read(dc.Id);
        });

    private Task<string> ReadAsync(McpTarget? target, Func<Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), target ?? new McpTarget(""), McpMirrors.ToolName(GetType(), method), false, ct);
            return await read();
        });
}

/// <summary>Call of an MCP tool: readable errors (API message as is; unexpected one: logged without detail), requested arming returned as text.</summary>
internal static class McpCalls
{
    /// <summary>
    ///     Name retyped wrong (confirmName): refusal that <see cref="McpArgumentFilter" /> traces (access denied, HTTP 400), like the gate's refusal
    ///     (<see cref="InfraMcpGate.RefusedAsync" />): every refusal leaves a trace.
    /// </summary>
    public static McpException NotConfirmed(string message) => new(message, ApiException.ConfirmationRequired(message));

    public static async Task<string> RunAsync(ILogger logger, Func<Task<string>> action)
    {
        try
        {
            return await action();
        }
        catch (McpArmingNeededException ex)
        {
            return ex.Message;
        }
        catch (ApiException ex)
        {
            throw new McpException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
        {
            logger.LogError(ex, "Serveur MCP de l'infrastructure : erreur inattendue");
            throw new McpException(Messages.Error_Mcp_Unexpected, ex);
        }
    }
}
