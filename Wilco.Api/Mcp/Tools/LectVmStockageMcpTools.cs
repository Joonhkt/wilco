using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: RAM release, relocations, restore, Ceph and datacenter backups". Reads only:
///     each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service. The plans
///     (relocation, Ceph) change nothing: the API reads them with GET or marks them <c>[ReadOnlyAction]</c>.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectVmStockageMcpTools(
    InfraMcpGate gate,
    IRamReclaimService ram,
    IRelocationService relocations,
    IPbsRestoreService restore,
    IPbsWriterService writers,
    ICephService ceph,
    ICephManageService cephManage,
    ICephSetupService cephSetup,
    IDiskEncryptionService encryption,
    IDatacenterBackupsService backups,
    IInventoryService inventory,
    ILogger<LectVmStockageMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string VmIdsHelp = "VM or CT numbers of the datacenter to move.";
    private readonly ILogger _Logger = logger;

    [McpServerTool(Name = "get_ram_reclaim_analyse", Title = "Analyse the RAM that can be reclaimed", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("RAM reclaim analysis per node and per VM of a datacenter, or of one node: used by Proxmox and by the guest, recoverable amount, method, why a VM is skipped. Nothing is written.")]
    [McpMirror(typeof(RamReclaimController), nameof(RamReclaimController.AnalyseAsync))]
    public Task<string> GetRamReclaimAnalyseAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Only this node. Omit for the whole datacenter.")] [MaxLength(64)] string? node = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await ram.AnalyseAsync(dc, string.IsNullOrWhiteSpace(node) ? null : node.Trim(), true, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ram_reclaim_node_summary", Title = "Get the RAM reclaimable on a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recoverable RAM of one node (the figure of its RAM tile) and whether the Reclaim button shows, above the threshold set in the settings.")]
    [McpMirror(typeof(RamReclaimController), nameof(RamReclaimController.NodeSummaryAsync))]
    public Task<string> GetRamReclaimNodeSummaryAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await ram.NodeSummaryAsync(dc, node.Trim(), ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_ram_reclaim_progress", Title = "Get a RAM reclaim run", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Progress of one RAM reclaim run (job id): per VM the step, planned and recovered RAM, then the nodes before and after.")]
    [McpMirror(typeof(RamReclaimController), nameof(RamReclaimController.ProgressAsync))]
    public Task<string> GetRamReclaimProgressAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Job id of the run.")] [Required] [MaxLength(64)] string jobId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await ram.ProgressAsync(dc, jobId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_relocation_plan", Title = "Plan a move to another datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Plan to move VMs to another datacenter: possible destinations and their path, nodes, storages and networks of the arrival, fate of each network card. Read only: nothing is moved.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.PlanAsync))]
    public Task<string> GetRelocationPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdsHelp)] [Required] [MinLength(1)] [MaxLength(200)] int[] vmIds,
        [Description("Destination datacenter id. Omit to list the possible ones.")] [MaxLength(64)] string? destinationId = null,
        [Description("Node of the arrival. Omit for the proposed one.")] [MaxLength(64)] string? node = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadVmsAsync(datacenter, vmIds, async targets => InfraMcpRules.Describe(await relocations.PlanAsync(targets,
            string.IsNullOrWhiteSpace(destinationId) ? null : destinationId.Trim(), string.IsNullOrWhiteSpace(node) ? null : node.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "check_relocation", Title = "Check the new addresses of a move", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Verdict of the new addresses (free, taken, outside the network) and of the arrival number of each VM (free, taken and by whom, or proposed). Read only; taken addresses are never shown.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.CheckAsync))]
    public Task<string> CheckRelocationAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdsHelp)] [Required] [MinLength(1)] [MaxLength(200)] int[] vmIds,
        [Description("Destination datacenter id.")] [Required] [MaxLength(64)] string destinationId,
        [Description("Network cards, one per entry: 'VM number, card key, arrival network, address' (address omitted: one is proposed). E.g. '101, net0, vmbr1, 10.0.0.5'.")] [MaxLength(200)] string[]? cards = null,
        [Description("Arrival numbers, one per entry: 'source:target' or 'source:auto' for the first free one. E.g. '101:2101'.")] [MaxLength(200)] string[]? numbers = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default)
    {
        var nics = InfraMcpRules.ParseRelocationNics(cards, out var nicProblem);
        var ids = InfraMcpRules.ParseRelocationVmIds(numbers, out var idProblem);
        if ((nicProblem ?? idProblem) is { } problem)
            return Task.FromResult(problem);
        return ReadVmsAsync(datacenter, vmIds, async targets => InfraMcpRules.Describe(await relocations.CheckAsync(targets,
            new RelocationIpCheckRequest { Targets = targets, DestinationId = destinationId.Trim(), Items = nics, VmIds = ids }, ct), InfraMcpRules.Limit(limit)), ct);
    }

    [McpServerTool(Name = "get_relocation_by_job", Title = "Get the moves of a job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The VM moves started by one job (job id): source, destination, mode, state, new address, reason of a failure, kept original.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.ByJobAsync))]
    public Task<string> GetRelocationByJobAsync([Description("Job id of the move.")] [Required] [MaxLength(64)] string jobId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await relocations.ByJobAsync(jobId.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_relocation_kept", Title = "Get the kept stopped VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("VMs kept stopped after a move to another datacenter (shown in the inventory as moved to ...): where they are, size, reminder date.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.KeptAsync))]
    public Task<string> GetRelocationKeptAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await relocations.KeptAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_restore_options", Title = "Get the choices to restore a backup file", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Choices to restore a backup archive of a storage as a new machine: free number, nodes, storages, machine that still holds the archive number. Read only.")]
    [McpMirror(typeof(BackupRestoreController), nameof(BackupRestoreController.OptionsAsync))]
    public Task<string> GetBackupRestoreOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Backup storage id.")] [Required] [MaxLength(64)] string storage,
        [Description("Archive volume id, e.g. nas:backup/vzdump-qemu-101-YYYY_MM_DD-hh_mm_ss.vma.zst.")] [Required] [MaxLength(512)] string volId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await restore.GetFileOptionsAsync(dc, storage.Trim(), volId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_storage", Title = "Get the backup storages", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Backup storages of a datacenter: type, shared or not, nodes that have it and nodes missing it, PBS datastore and namespace.")]
    [McpMirror(typeof(BackupStoragesController), nameof(BackupStoragesController.GetAsync), WholeDatacenter = true)]
    public Task<string> GetBackupStorageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await writers.GetBackupStoragesAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_datacenters", Title = "Get Ceph on each datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("For each datacenter I can see: Ceph installed or not, health, capacity, OSD counts, placement groups, monitors down, alerts, flags.")]
    [McpMirror(typeof(CephController), nameof(CephController.GetDatacentersAsync))]
    public Task<string> GetCephDatacentersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await ceph.GetDatacentersAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_pause", Title = "Get the Ceph pause state", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether Ceph is paused on a datacenter (noout, norebalance, nobackfill, norecover flags), other flags set, and why a pause is blocked.")]
    [McpMirror(typeof(CephController), nameof(CephController.GetPauseAsync))]
    public Task<string> GetCephPauseAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await ceph.GetPauseAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_log", Title = "Get the Ceph log", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Ceph cluster log of a datacenter, the most recent lines first, read from one node. Read only.")]
    [McpMirror(typeof(CephManageController), nameof(CephManageController.LogAsync))]
    public Task<string> GetCephLogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Last lines to show (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephManage.LogAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_encryption", Title = "Get the Ceph disk encryption", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("OSDs of a datacenter and whether their disk is encrypted, with the errors met while reading. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetEncryptionAsync))]
    public Task<string> GetCephEncryptionAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await encryption.CephAsync(await inventory.GetDatacenterAsync(dc, ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_plan", Title = "Get the Ceph setup plan", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Nodes and the state of Ceph on each (absent, installed, initialised, ready), roles in place, free disks and the choices proposed by default. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetPlanAsync))]
    public Task<string> GetCephPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.PlanAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_restart_plan", Title = "Get the Ceph restart plan of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether the Ceph daemons of a node can stop now (Ceph's own answer) and the order they would restart in. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RestartPlanAsync))]
    public Task<string> GetCephRestartPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.RestartPlanAsync(dc, node.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_osd", Title = "Get what can be done to an OSD", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of one OSD read from its node (id such as 3): what its restart or removal would do, and the checks that apply. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetOsdAsync))]
    public Task<string> GetCephOsdAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("OSD number.")] [Range(0, 100000)] int osdId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.OsdInfoAsync(dc, osdId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_failures", Title = "Get the stopped Ceph services", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Ceph services (OSD, monitor) that are stopped on a datacenter and why they can or cannot be started again. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetFailuresAsync))]
    public Task<string> GetCephFailuresAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.FailuresAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_alerts", Title = "Get the Ceph crashes and alerts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent Ceph crashes and alerts of a datacenter; 'Blocked' says why they cannot be cleaned. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetAlertsAsync))]
    public Task<string> GetCephAlertsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.AlertsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_consistency", Title = "Get the Ceph consistency gaps", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Gaps between the Ceph configuration of the nodes and the cluster (leftover config, folders, services), each with its proposed repair. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetConsistencyAsync))]
    public Task<string> GetCephConsistencyAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.ConsistencyAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_orphan", Title = "Get an orphan OSD disk", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("State of a disk that still carries an OSD the cluster no longer knows (node and disk name such as sdb): whether it can be wiped. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetOrphanAsync))]
    public Task<string> GetCephOrphanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Disk, e.g. sdb or /dev/sdb.")] [Required] [MaxLength(64)] string disk,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.OrphanInfoAsync(dc, node.Trim(), InfraMcpRules.DiskName(disk), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_ceph_create_plan", Title = "Get the new Ceph pool plan", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a new Ceph pool needs to be created: nodes, rules, existing pools and the defaults proposed, read from Ceph. Nothing is changed.")]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.GetCreatePlanAsync))]
    public Task<string> GetCephCreatePlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await cephSetup.CreatePlanAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_datacenter_backup", Title = "Get the backups of a datacenter", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Backups of each VM of a datacenter: last backup, jobs and storages that cover it; 'Error' says when the backup storages could not be read.")]
    [McpMirror(typeof(DatacenterBackupsController), nameof(DatacenterBackupsController.GetAsync))]
    public Task<string> GetDatacenterBackupAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await backups.GetAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    /// <summary>
    ///     Read on VMs of a datacenter (relocation): the action's function is checked on each one, like the API which sets aside those
    ///     outside the scope; a single one refused, and nothing is read.
    /// </summary>
    private Task<string> ReadVmsAsync(string datacenter, int[] vmIds, Func<IReadOnlyList<GuestTarget>, Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(_Logger, async () =>
        {
            var dc = await Gate.DatacenterAsync(datacenter, ct);
            var mirror = McpMirrors.Of(GetType(), method);
            var tool = McpMirrors.ToolName(GetType(), method);
            foreach (var vmId in vmIds.Distinct())
                await Gate.CheckAsync(mirror, new McpTarget(dc.Id, vmId), tool, false, ct);
            return await read([.. vmIds.Distinct().Select(vmId => new GuestTarget { DatacenterId = dc.Id, VmId = vmId })]);
        });
}
