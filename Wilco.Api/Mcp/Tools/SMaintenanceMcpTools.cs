using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: node maintenance": Helper-Scripts script, host backup and restore,
///     maintenance of a node (launched, resumed, scheduled, return ignored), update of the whole cluster, HA shutdown policy. Each tool
///     takes over the checks of its action (<see cref="McpMirrorAttribute" />) on its target: an action checked on a node is checked on that node,
///     like the API (node member of an object group: only its VMs named, those of others counted, the steps of the whole cluster
///     refused by the service). A maintenance first returns its preview and its previewId, then only acts with it, under the screen's arming.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SMaintenanceMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    INewVmService newVm,
    IHostBackupService hostBackups,
    IMaintenanceService maintenance,
    IMaintenanceScheduleService schedules,
    IJobRunner jobs,
    IHttpContextAccessor http,
    ILogger<SMaintenanceMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string NodeHelp = "Node name.";
    private const string PreviewHelp = "previewId of the preview just shown, once the user agreed.";
    private const string LimitHelp = "Lines at most in the answer (default 100).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [McpServerTool(Name = "launch_helper_script", Title = "Create a container with a Helper-Scripts script", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Run a Helper-Scripts script as root on the node to create an LXC with this name, VNet IP, storage and size. Returns the job." + Arming)]
    [McpMirror(typeof(HelperScriptController), nameof(HelperScriptController.LaunchHelperScriptAsync))]
    public Task<string> LaunchHelperScriptAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Script slug from the catalogue.")] [Required] [MaxLength(128)] string slug,
        [Description("Name of the new container.")] [Required] [MaxLength(63)] string name,
        [Description("VNet of the container.")] [Required] [MaxLength(64)] string vnet,
        [Description("Last octet of its IPv4 in the VNet.")] [Range(2, 254)] int octet,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Storage of its disk.")] [Required] [MaxLength(64)] string storage,
        [Description("Disk size in GB.")] [Range(1, 65536)] int diskGb,
        [Description("vCPUs.")] [Range(1, 512)] int cores,
        [Description("RAM in MB.")] [Range(16, 4194304)] int memoryMb, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(LaunchHelperScriptAsync), datacenter, ct);
            var request = new HelperScriptRequest
            {
                Slug = slug.Trim(), Name = name.Trim(), Vnet = vnet.Trim(), Octet = octet, Node = node.Trim(), Storage = storage.Trim(), DiskGb = diskGb,
                Cores = cores, MemoryMb = memoryMb
            };
            return await ArmedAsync(gate, inventory, GetType(), nameof(LaunchHelperScriptAsync), dc, TokenArmingRules.HelperScript, request.Name, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SMaint_HelperScript, request.Name, request.Slug),
                    await newVm.LaunchHelperScriptAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "backup_host_backup", Title = "Back up the host configuration now", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Back up the configuration of a node to the default PBS now, like the 'Back up now' button on its sheet (exempt from arming, like " +
                 "the screen). Returns the state read again.")]
    [McpMirror(typeof(HostBackupController), nameof(HostBackupController.BackupAsync))]
    public Task<string> BackupHostBackupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(BackupHostBackupAsync), datacenter, ct, host);
            // Exempted from arming by the veto's allow list, as on screen: the request only happens if the veto refuses anyway.
            return await ArmedAsync(gate, inventory, GetType(), nameof(BackupHostBackupAsync), dc, TokenArmingRules.HostBackupNow, host, async () =>
                InfraMcpRules.Done(F(Messages.Mcp_SMaint_HostBackup, host),
                    InfraMcpRules.NodeReport(await hostBackups.BackupAsync(dc.Id, host, gate.User, ct), InfraMcpRules.Limit(limit))), ct, armFirst: false);
        });

    [McpServerTool(Name = "restore_host_backup", Title = "Restore a host backup alongside", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Put a host backup copy alongside on the node, never over live files; returns the folder. The user types the node name as confirmName." + Arming)]
    [McpMirror(typeof(HostBackupController), nameof(HostBackupController.RestoreAsync))]
    public Task<string> RestoreHostBackupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Time of the copy, Unix seconds (see get_host_backup).")] [Range(1, long.MaxValue)] long backupTime,
        [Description("Parts to take back: Network, Ssh, Etc, Cluster, Root, Cron.")] [Required] [MaxLength(6)] string[] parts,
        [Description("The node name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(RestoreHostBackupAsync), datacenter, ct, host);
            if (!InfraMcpRules.ConfirmsObject(confirmName, host))
                throw await RefusedAsync(gate, GetType(), nameof(RestoreHostBackupAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            var chosen = InfraMcpRules.HostRestoreParts(parts)
                         ?? throw await RefusedAsync(gate, GetType(), nameof(RestoreHostBackupAsync), Messages.Mcp_SMaint_BadParts);
            return await ArmedAsync(gate, inventory, GetType(), nameof(RestoreHostBackupAsync), dc, TokenArmingRules.HostRestore, host, async () =>
                InfraMcpRules.Done(F(Messages.Mcp_SMaint_HostRestore, host), InfraMcpRules.NodeReport(
                    await hostBackups.RestoreAsync(dc.Id, host, new HostRestoreRequest { BackupTime = backupTime, Parts = chosen }, gate.User, ct), InfraMcpRules.MaxLimit)), ct);
        });

    [McpServerTool(Name = "start_maintenance", Title = "Start the maintenance of a node", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Maintenance of one node with the chosen steps. First call: the preview and its previewId; call again with it once agreed. Returns the job." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.StartAsync))]
    public Task<string> StartMaintenanceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LectNoeuds1McpTools.OperationsHelp)] [MaxLength(128)] string? operations = null,
        [Description(LectNoeuds1McpTools.UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(LectNoeuds1McpTools.RebootHelp)] [AllowedValues("IfRequired", "Always", "Never")] string? reboot = null,
        [Description(LectNoeuds1McpTools.NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Update in place only: nothing is emptied or restarted (default false).")] bool updateInPlace = false,
        [Description(PreviewHelp)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(StartMaintenanceAsync), datacenter, ct, host);
            var request = LectNoeuds1McpTools.NodeRequest(operations, updateMode, reboot, nonMigratable, updateInPlace);
            if (await AskAsync("start_maintenance", dc, host, request, previewId, limit, ct) is { } ask)
                return ask;
            return await ArmedAsync(gate, inventory, GetType(), nameof(StartMaintenanceAsync), dc, TokenArmingRules.MaintenanceStart, host, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SMaint_Maintenance, host), await maintenance.StartAsync(dc.Id, host, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "resume_maintenance", Title = "Resume a stopped maintenance", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Resume a node maintenance stopped before its end (interrupted, API restart, failure): same job, from its first unfinished step. " +
                 "Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.ResumeAsync))]
    public Task<string> ResumeMaintenanceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Job id of the maintenance (see list_jobs).")] [Required] [MaxLength(64)] string jobId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ResumeMaintenanceAsync), datacenter, ct);
            var id = jobId.Trim();
            // Job of another datacenter or unknown: refusal traced, like the service (404), before any arming request.
            if ((jobs.Get(id) ?? await jobs.GetAsync(id, ct)) is not { } job || job.DatacenterId != dc.Id)
                throw await gate.RefusedAsync(McpMirrors.ToolName(GetType(), nameof(ResumeMaintenanceAsync)), StatusCodes.Status404NotFound, Messages.Jobs_NotFound);
            return await ArmedAsync(gate, inventory, GetType(), nameof(ResumeMaintenanceAsync), dc, TokenArmingRules.MaintenanceResume, job.Title, async () =>
                InfraMcpRules.EcrJob(job.Title, await maintenance.ResumeAsync(dc.Id, id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "schedule_maintenance", Title = "Schedule the maintenance of a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Schedule a node maintenance, run later in my name, checks redone then. First call: the preview and its previewId; call again with it." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.ScheduleAsync))]
    public Task<string> ScheduleMaintenanceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("When, ISO 8601 with offset (2026-11-20T22:00+01:00).")] [Required] [MaxLength(40)] string runAt,
        [Description(LectNoeuds1McpTools.OperationsHelp)] [MaxLength(128)] string? operations = null,
        [Description(LectNoeuds1McpTools.UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(LectNoeuds1McpTools.RebootHelp)] [AllowedValues("IfRequired", "Always", "Never")] string? reboot = null,
        [Description(LectNoeuds1McpTools.NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Update in place only (default false).")] bool updateInPlace = false,
        [Description(PreviewHelp)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(ScheduleMaintenanceAsync), datacenter, ct, host);
            var at = InfraMcpRules.RunAt(runAt) ?? throw await RefusedAsync(gate, GetType(), nameof(ScheduleMaintenanceAsync), Messages.Mcp_SMaint_BadRunAt);
            var request = LectNoeuds1McpTools.NodeRequest(operations, updateMode, reboot, nonMigratable, updateInPlace);
            if (await AskAsync("schedule_maintenance", dc, host, request, previewId, limit, ct, at) is { } ask)
                return ask;
            var inputs = http.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context) : null;
            return await ArmedAsync(gate, inventory, GetType(), nameof(ScheduleMaintenanceAsync), dc, TokenArmingRules.MaintenanceSchedule, host, async () =>
            {
                var row = await schedules.ScheduleAsync(dc.Id, host, new MaintenanceScheduleRequest { Maintenance = request, RunAt = at }, gate.User, inputs, ct);
                return F(Messages.Mcp_SMaint_Scheduled, row.Id, row.Title, MaintenanceScheduleRules.When(row.RunAt));
            }, ct);
        });

    [McpServerTool(Name = "dismiss_maintenance_return", Title = "Dismiss the return of evacuated VMs", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The VMs evacuated from a node stay where they are and no longer wait for their return ('Bring back' banner). Nothing is written to " +
                 "Proxmox. Returns how many VMs were waiting.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.DismissReturnAsync))]
    public Task<string> DismissMaintenanceReturnAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(gate, GetType(), nameof(DismissMaintenanceReturnAsync), datacenter, ct, host);
            return await RefusingAsync(gate, GetType(), nameof(DismissMaintenanceReturnAsync), async () =>
                F(Messages.Mcp_SMaint_ReturnDismissed, host, await maintenance.DismissReturnAsync(dc.Id, host, gate.User, ct)));
        });

    [McpServerTool(Name = "start_maintenance_cluster", Title = "Update the whole cluster", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Maintenance of every server in turn, stop at the first failure. First call: the plan and its previewId; call again with it once agreed." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.StartClusterAsync))]
    public Task<string> StartMaintenanceClusterAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(LectNoeuds1McpTools.ClusterOrderHelp)] [MaxLength(512)] string? order = null,
        [Description(LectNoeuds1McpTools.ActionHelp)] [AllowedValues("Update", "Reboot", "MoveOnly")] string? action = null,
        [Description(LectNoeuds1McpTools.UpdateModeHelp)] [AllowedValues("ssh", "semaphore", "console", "manual")] string? updateMode = null,
        [Description(LectNoeuds1McpTools.NonMigratableHelp)] [AllowedValues("Cancel", "Shutdown")] string? nonMigratable = null,
        [Description("Do not bring the moved VMs back between two servers (default false).")] bool keepMoved = false,
        [Description(LectNoeuds1McpTools.ByZoneHelp)] bool byZone = false,
        [Description(PreviewHelp)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(StartMaintenanceClusterAsync), datacenter, ct);
            var request = LectNoeuds1McpTools.ClusterRequest(order, action, nonMigratable, keepMoved, byZone) with
            {
                UpdateMode = LectNoeuds1McpTools.Parse<MaintenanceUpdateMode>(updateMode, nameof(updateMode))
            };
            // The plan re-read right now: what the person saw (servers, VMs, targets, verdict) must be what will be launched.
            var plan = await maintenance.PlanClusterAsync(dc.Id, request, ct);
            // "Zone by zone": the groups and their verdict are part of what is accepted (a group switched to node by node changes the identifier).
            var zones = request.ByZone ? ":zones:" + string.Join("|", plan.Zones.Select(z => $"{z.Name}={z.Together}")) : "";
            var id = InfraMcpRules.ClusterPlanPreviewId(dc.Id, plan, $"{request.Action}:{request.UpdateMode}:{request.NonMigratable}{zones}");
            if (!McpPreviewRules.Check(id, previewId))
                return InfraMcpRules.PreviewAsk(id, !string.IsNullOrWhiteSpace(previewId), InfraMcpRules.NodeReport(plan, InfraMcpRules.Limit(limit)));
            // The armed action says "zone by zone": the person who arms knows that servers will restart together.
            var target = request.ByZone ? F(Messages.Zone_ArmingTarget, dc.Name) : dc.Name;
            return await ArmedAsync(gate, inventory, GetType(), nameof(StartMaintenanceClusterAsync), dc, TokenArmingRules.MaintenanceCluster, target, async () =>
                // The verdict of the groups and the fate of the VMs on local disk of the accepted plan go with the request: different at launch, nothing is launched.
                InfraMcpRules.EcrJob(F(Messages.Mcp_SMaint_ClusterUpdate, dc.Name),
                    await maintenance.StartClusterAsync(dc.Id, request with { ZonesSeen = request.ByZone ? plan.Zones : null, LocalDisksSeen = plan.LocalDiskGuests }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "set_maintenance_ha_migrate_policy", Title = "Set the HA shutdown policy to migrate", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the HA shutdown policy of the datacenter to 'migrate' (cluster options): a node rebooted or shut down then enters HA maintenance " +
                 "on its own." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.SetHaMigratePolicyAsync))]
    public Task<string> SetMaintenanceHaMigratePolicyAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(SetMaintenanceHaMigratePolicyAsync), datacenter, ct);
            return await ArmedAsync(gate, inventory, GetType(), nameof(SetMaintenanceHaMigratePolicyAsync), dc, TokenArmingRules.HaPolicy, dc.Name, async () =>
                InfraMcpRules.Done(F(Messages.Mcp_SMaint_HaPolicy, dc.Name), await maintenance.SetHaMigratePolicyAsync(dc.Id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "cancel_maintenance_schedule", Title = "Cancel a scheduled maintenance", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Cancel a scheduled maintenance (or clear a refused one), see list_maintenance_schedule. Only on a datacenter or node where I have " +
                 "the node maintenance. Nothing is written to Proxmox." + Arming)]
    [McpMirror(typeof(MaintenanceSchedulesController), nameof(MaintenanceSchedulesController.CancelAsync))]
    public Task<string> CancelMaintenanceScheduleAsync([Description("Schedule id (see list_maintenance_schedule).")] [Range(1, int.MaxValue)] int id,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), nameof(CancelMaintenanceScheduleAsync));
            await gate.CheckAsync(McpMirrors.Of(GetType(), nameof(CancelMaintenanceScheduleAsync)), new McpTarget(""), tool, true, ct);
            Task<string> Cancel() => RefusingAsync(gate, GetType(), nameof(CancelMaintenanceScheduleAsync), async () =>
            {
                await schedules.CancelAsync(id, gate.User, ct);
                return F(Messages.Mcp_SMaint_Unscheduled, id);
            });

            // Unknown, or outside the scope: refused by the service.
            if ((await schedules.ListAsync(ct)).FirstOrDefault(s => s.Id == id) is not { } schedule)
                return await Cancel();
            var record = await inventory.GetDatacenterAsync(schedule.DatacenterId, ct);
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.MaintenanceUnschedule, null, InfraMcpRules.ArmingName($"{schedule.Node} (id {id})"))],
                Cancel, ct);
        });

    /// <summary>
    ///     Maintenance preview re-read right now: without previewId, or if it no longer matches (a VM arrived, left, another target),
    ///     the preview and its identifier; null when the person has seen exactly what will be launched.
    /// </summary>
    /// <remarks><paramref name="runAt" />: time of a scheduled maintenance, in the identifier and in the preview (another time, a new preview).</remarks>
    private async Task<string?> AskAsync(string tool, DatacenterDto dc, string node, MaintenanceRequest request, string? previewId, int? limit, CancellationToken ct,
        DateTimeOffset? runAt = null)
    {
        var preview = await maintenance.PreviewAsync(dc.Id, node, request, ct);
        var id = InfraMcpRules.MaintenancePreviewId(tool, dc.Id, preview, runAt);
        var report = InfraMcpRules.NodeReport(preview, InfraMcpRules.Limit(limit));
        return McpPreviewRules.Check(id, previewId)
            ? null
            : InfraMcpRules.PreviewAsk(id, !string.IsNullOrWhiteSpace(previewId),
                runAt is { } at ? F(Messages.Mcp_SMaint_PreviewRunAt, MaintenanceScheduleRules.When(at)) + Environment.NewLine + report : report);
    }

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
