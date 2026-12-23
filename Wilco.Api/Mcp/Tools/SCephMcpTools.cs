using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: Ceph": pools (PG, autoscaler, quota, settings, creation), flags, OSD (restart, stop,
///     start, add, recreate, remove, erase an orphan), configuration, consistency, sites, alignment, check and repair of PGs.
///     Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />): node maintenance on the whole
///     datacenter, never less (an action on an OSD too, like the API); then the arming as on screen (object and value named in the request)
///     and the same service. Removing an OSD or erasing an orphan disk requires the name retyped by the person, checked before any call.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SCephMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    ICephService ceph,
    ICephManageService manage,
    ICephSetupService setup,
    ILogger<SCephMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Pool = "Ceph pool name (see get_ceph).";
    private const string Osd = "OSD number (3 for osd.3; see get_ceph).";
    private const string Ignore = "Act even if the Ceph consistency check finds issues (the screen's 'ignore' box). Default false.";
    private const string Disks = "Disks as node:/dev/sdX (see get_ceph_plan).";
    private const string Job = " Returns the job; wait with wait_job.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ pools

    [McpServerTool(Name = "apply_ceph_pg", Title = "Apply a PG count to a pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Write the PG count the Ceph report proposes for a pool (recommendation, or first step of a big rise), checked again against Ceph." + Arming)]
    [McpMirror(typeof(CephController), nameof(CephController.ApplyPgAsync))]
    public Task<string> ApplyCephPgAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Pool)] [Required] [MaxLength(128)] string pool,
        [Description("PG count, as proposed by get_ceph.")] [Range(1, 32768)] int pgNum, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephPg, _ => InfraMcpRules.CephPoolValueName(pool, pgNum), dc =>
            OperationAsync(Messages.Mcp_SCeph_Pool, pool.Trim(), () => ceph.ApplyPgAsync(dc.Id, pool.Trim(), pgNum, gate.User, ct)), ct);

    [McpServerTool(Name = "set_ceph_autoscale", Title = "Set the autoscaler of a pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the PG autoscaler of a pool: on, warn (only warn) or off." + Arming)]
    [McpMirror(typeof(CephController), nameof(CephController.SetAutoscaleAsync))]
    public Task<string> SetCephAutoscaleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Pool)] [Required] [MaxLength(128)] string pool,
        [Description("Mode.")] [Required] [AllowedValues("on", "warn", "off")] string mode, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephAutoscale, _ => InfraMcpRules.CephPoolValueName(pool, mode), dc =>
            OperationAsync(Messages.Mcp_SCeph_Pool, pool.Trim(), () => ceph.SetAutoscaleAsync(dc.Id, pool.Trim(), mode, gate.User, ct)), ct);

    [McpServerTool(Name = "set_ceph_pause", Title = "Pause or resume Ceph, or set one flag", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Pause Ceph (noout, norebalance; advanced: also nobackfill, norecover) or resume it; with flag, set or remove that flag only." + Arming)]
    [McpMirror(typeof(CephController), nameof(CephController.SetPauseAsync))]
    public Task<string> SetCephPauseAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("True to pause (or set the flag), false to resume (or remove it).")] bool pause,
        [Description("Pause also recovery and backfill.")] bool advanced = false,
        [Description("One flag to set or remove instead.")] [MaxLength(32)] string? flag = null,
        [Description("When resuming and noout is set but was not set by the application (the get_ceph_pause state says so): true removes it with the other flags, false or left out keeps it (default).")]
        bool? removeNoout = null, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephFlags, _ => InfraMcpRules.CephFlagsName(pause, advanced, flag), dc =>
            OperationAsync(Messages.Mcp_SCeph_Ceph, dc.Name, () => ceph.SetPauseAsync(dc.Id,
                new CephPauseRequest { Pause = pause, Advanced = advanced, Flag = string.IsNullOrWhiteSpace(flag) ? null : flag.Trim(), RemoveNoout = removeNoout }, gate.User, ct)), ct);

    [McpServerTool(Name = "edit_ceph_pool", Title = "Change a Ceph pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a pool like its pencil on the Ceph page: copies, minimum, target ratio, autoscaler; what is left out is kept." + Job + Arming)]
    [McpMirror(typeof(CephManageController), nameof(CephManageController.EditPoolAsync))]
    public Task<string> EditCephPoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Pool)] [Required] [MaxLength(128)] string pool,
        [Description("Copies. Omit to keep.")] [Range(1, 10)] int? size = null,
        [Description("Minimum copies to write. Omit to keep.")] [Range(1, 10)] int? minSize = null,
        [Description("Target ratio (0 to 1). Omit to keep.")] [Range(0d, 1d)] double? targetRatio = null,
        [Description("Autoscaler. Omit to keep.")] [AllowedValues("on", "warn", "off")] string? autoscale = null, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephPoolEdit, _ => pool.Trim(), async dc =>
        {
            var current = (await ceph.GetPageOverviewAsync(dc.Id, false, ct)).Pools.FirstOrDefault(p => p.Name == pool.Trim())
                          ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, F(Messages.Ceph_Pg_UnknownPool, pool.Trim()));
            var request = InfraMcpRules.CephPoolEdit(current, size, minSize, targetRatio, autoscale);
            return InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Pool, current.Name), await manage.EditPoolAsync(dc.Id, current.Name, request, gate.User, ct));
        }, ct);

    [McpServerTool(Name = "set_ceph_quota", Title = "Set the size quota of a pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the size quota of a pool in bytes (0 removes it), through the maintenance SSH key." + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.SetQuotaAsync))]
    public Task<string> SetCephQuotaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Pool)] [Required] [MaxLength(128)] string pool,
        [Description("Quota in bytes; 0 removes it.")] [Range(0L, long.MaxValue)] long bytes, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephQuota, _ => InfraMcpRules.CephPoolValueName(pool, bytes), dc =>
            OperationAsync(Messages.Mcp_SCeph_Pool, pool.Trim(), () => setup.SetQuotaAsync(dc.Id, pool.Trim(), new CephQuotaRequest { Bytes = bytes }, gate.User, ct)), ct);

    [McpServerTool(Name = "create_ceph_pool", Title = "Create a Ceph pool", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a pool like New pool on the Ceph page (see get_ceph_create_plan), with its Proxmox storage." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.CreatePoolAsync))]
    public Task<string> CreateCephPoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("New pool name.")] [Required] [MaxLength(128)] string name,
        [Description("Use: rbd (default), cephfs or rgw.")] [MaxLength(16)] string? application = null,
        [Description("Copies (default 3).")] [Range(1, 10)] int size = 3,
        [Description("Minimum copies (default 2).")] [Range(1, 10)] int minSize = 2,
        [Description("Autoscaler (default on).")] [AllowedValues("on", "warn", "off")] string? autoscale = null,
        [Description("PG count; omit for the default.")] [Range(1, 32768)] int? pgNum = null,
        [Description("CRUSH rule; omit for the default.")] [MaxLength(128)] string? crushRule = null,
        [Description("Target size in GiB.")] [Range(1L, 1L << 40)] long? targetGib = null,
        [Description("Add the Proxmox storage (RBD only; default true).")] bool addStorage = true, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephPoolCreate, _ => name.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Pool, name.Trim()), await setup.CreatePoolAsync(dc.Id, new CephPoolCreateRequest
            {
                Name = name.Trim(), Application = string.IsNullOrWhiteSpace(application) ? "rbd" : application.Trim(), Size = size, MinSize = minSize,
                Autoscale = autoscale ?? "on", PgNum = pgNum, CrushRule = string.IsNullOrWhiteSpace(crushRule) ? null : crushRule.Trim(), TargetGib = targetGib,
                AddStorage = addStorage
            }, gate.User, ct)), ct);

    [McpServerTool(Name = "create_ceph_fs", Title = "Create a CephFS", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a CephFS like New CephFS: missing metadata servers on the chosen nodes first, then its pools and its Proxmox storage." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.CreateFsAsync))]
    public Task<string> CreateCephFsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("CephFS name.")] [Required] [MaxLength(128)] string name,
        [Description("Nodes that get a metadata server.")] [Required] [MaxLength(64)] string[] mdsNodes,
        [Description("PG count of the data pool (default 128).")] [Range(1, 32768)] int pgNum = 128,
        [Description("Add the Proxmox storage (default true).")] bool addStorage = true, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephFsCreate, _ => name.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Fs, name.Trim()), await setup.CreateFsAsync(dc.Id, new CephFsCreateRequest
            {
                Name = name.Trim(), MdsNodes = [.. mdsNodes.Select(n => n.Trim()).Where(n => n.Length > 0)], PgNum = pgNum, AddStorage = addStorage
            }, gate.User, ct)), ct);

    [McpServerTool(Name = "scrub_ceph", Title = "Deep scrub a PG or a pool", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Deep scrub one PG or a whole pool (give one of them); refused while noscrub or nodeep-scrub is set." + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.ScrubAsync))]
    public Task<string> ScrubCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("PG id (e.g. 2.1f).")] [MaxLength(32)] string? pg = null,
        [Description(Pool)] [MaxLength(128)] string? pool = null, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephScrub, dc => InfraMcpRules.ScrubRequest(pg, pool) is var scrub && (scrub.Pg ?? scrub.Pool) is { } one ? one : dc.Name, dc =>
        {
            // An empty field counts as a missing field: never "pool inconnu ''" nor a target without a name.
            var scrub = InfraMcpRules.ScrubRequest(pg, pool);
            return OperationAsync(scrub.Pg is not null ? Messages.Mcp_SCeph_Pg : Messages.Mcp_SCeph_Pool, scrub.Pg ?? scrub.Pool,
                () => setup.ScrubAsync(dc.Id, scrub, gate.User, ct));
        }, ct);

    [McpServerTool(Name = "repair_ceph_pg", Title = "Repair a damaged PG", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Repair a PG that Ceph reports damaged (ceph pg repair), through the maintenance SSH key." + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RepairPgAsync))]
    public Task<string> RepairCephPgAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("PG id (e.g. 2.1f).")] [Required] [MaxLength(32)] string pg, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephPgRepair, _ => pg.Trim(), dc =>
            OperationAsync(Messages.Mcp_SCeph_Pg, pg.Trim(), () => setup.RepairPgAsync(dc.Id, new CephPgRepairRequest { Pg = pg.Trim() }, gate.User, ct)), ct);

    // ------------------------------------------------------------------ OSD

    [McpServerTool(Name = "restart_ceph_osd", Title = "Restart an OSD", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Restart an OSD: noout set, restart, OSD awaited back, noout removed." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RestartOsdAsync))]
    public Task<string> RestartCephOsdAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Osd)] [Range(0, 1_000_000)] int osdId, [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        OsdAsync(datacenter, osdId, TokenArmingRules.CephOsdRestart, dc => setup.RestartOsdAsync(dc.Id, osdId, gate.User, ignoreConsistency, ct), ct);

    [McpServerTool(Name = "stop_ceph_osd", Title = "Stop an OSD", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Stop a running OSD; refused when Ceph says stopping it is not safe." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.StopOsdAsync))]
    public Task<string> StopCephOsdAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Osd)] [Range(0, 1_000_000)] int osdId, [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        OsdAsync(datacenter, osdId, TokenArmingRules.CephOsdStop, dc => setup.StopOsdAsync(dc.Id, osdId, gate.User, ignoreConsistency, ct), ct);

    [McpServerTool(Name = "start_ceph_osd", Title = "Start an OSD", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Start a stopped OSD: systemd block lifted, start, OSD awaited back." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.StartOsdAsync))]
    public Task<string> StartCephOsdAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Osd)] [Range(0, 1_000_000)] int osdId, [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        OsdAsync(datacenter, osdId, TokenArmingRules.CephOsdStart, dc => setup.StartOsdAsync(dc.Id, osdId, gate.User, ignoreConsistency, ct), ct);

    [McpServerTool(Name = "add_ceph_osds", Title = "Create OSDs on free disks", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create one OSD per free disk, one by one, each awaited up and in; stops at the first failure." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.AddOsdsAsync))]
    public Task<string> AddCephOsdsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Disks)] [Required] [MaxLength(64)] string[] disks,
        [Description("Device class (hdd, ssd, nvme); omit for automatic.")] [MaxLength(16)] string? deviceClass = null,
        [Description("Ceph encryption (dm-crypt).")] bool encrypted = false,
        [Description("Self-encrypting drive (SED).")] bool hardware = false,
        [Description("The user confirmed the SED range of the disks.")] bool hardwareRangeConfirmed = false,
        [Description("Separate DB device.")] [MaxLength(64)] string? dbDevice = null,
        [Description("Separate WAL device.")] [MaxLength(64)] string? walDevice = null,
        [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephOsdAdd, _ => InfraMcpRules.CephDisksName(DiskRefs(disks)), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Ceph, dc.Name), await setup.AddOsdsAsync(dc.Id, new CephOsdBatchRequest
            {
                Disks = DiskRefs(disks), DeviceClass = Blank(deviceClass), Encrypted = encrypted, Hardware = hardware, HardwareRangeConfirmed = hardwareRangeConfirmed,
                DbDevice = Blank(dbDevice), WalDevice = Blank(walDevice), IgnoreConsistency = ignoreConsistency
            }, gate.User, ct)), ct, DisksRefusal(disks));

    [McpServerTool(Name = "recreate_ceph_osd", Title = "Recreate an OSD", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Recreate an OSD on its disk: Ceph healthy, then out, wait until empty, stop, delete (disk wiped), create, start." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RecreateOsdAsync))]
    public Task<string> RecreateCephOsdAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Osd)] [Range(0, 1_000_000)] int osdId, [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        OsdAsync(datacenter, osdId, TokenArmingRules.CephOsdRecreate,
            dc => setup.RecreateOsdAsync(dc.Id, osdId, new CephOsdRecreateRequest { IgnoreConsistency = ignoreConsistency }, gate.User, ct), ct);

    [McpServerTool(Name = "remove_ceph_osd", Title = "Remove an OSD", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove an OSD for good (disk wiped). Ask the user to type osd.N and pass it as confirmName." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RemoveOsdAsync))]
    public Task<string> RemoveCephOsdAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Osd)] [Range(0, 1_000_000)] int osdId,
        [Description("osd.N, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(32)] string confirmName,
        [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        OsdAsync(datacenter, osdId, TokenArmingRules.CephOsdRemove,
            dc => setup.RemoveOsdAsync(dc.Id, osdId, new CephOsdRemoveRequest { Confirm = confirmName.Trim(), IgnoreConsistency = ignoreConsistency }, gate.User, ct), ct,
            refusal: ConfirmNameRules.Matches(confirmName, CephSetupRules.OsdName(osdId)) ? null : Messages.Mcp_EcrInfra_NotConfirmed);

    [McpServerTool(Name = "wipe_ceph_orphan", Title = "Wipe an orphan OSD disk", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Wipe the disk of an orphan OSD (see get_ceph_orphan). Ask the user to type the disk name (sdd) as confirmName." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.WipeOrphanAsync))]
    public Task<string> WipeCephOrphanAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Disk name: sdX, vdX or nvmeXnY.")] [Required] [MaxLength(32)] string disk,
        [Description("The disk name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephOrphanWipe, _ => $"{node.Trim()} {disk.Trim()}", async dc =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Disk, disk.Trim(), node.Trim()),
                    await setup.WipeOrphanAsync(dc.Id, node.Trim(), disk.Trim(), new CephOrphanWipeRequest { Confirm = confirmName.Trim() }, gate.User, ct)), ct,
            refusal: CephOrphanRules.DevPathOf(disk.Trim()) is not { } devPath ? F(Messages.CephOrphan_BadDisk, disk.Trim())
                : CephOrphanRules.IsConfirmed(confirmName, devPath) ? null : Messages.Mcp_EcrInfra_NotConfirmed);

    [McpServerTool(Name = "unblock_ceph", Title = "Unblock and restart a Ceph service", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Unblock and restart a stopped OSD, or restart a monitor out of quorum (see get_ceph_failures), then follow recovery to HEALTH_OK." +
                 Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.UnblockAsync))]
    public Task<string> UnblockCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Service as listed by get_ceph_failures (osd.3, mon.pve1).")] [Required] [MaxLength(64)] string service,
        [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephUnblock, _ => service.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Service, service.Trim()), await setup.UnblockAsync(dc.Id, service.Trim(), gate.User, ignoreConsistency, ct)), ct);

    // ------------------------------------------------------------------ cluster

    [McpServerTool(Name = "start_ceph", Title = "Set up Ceph", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Set up Ceph (see get_ceph_plan): install, initialize, monitors, managers, OSD, pool." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.StartAsync))]
    public Task<string> StartCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Nodes where Ceph gets installed.")] [MaxLength(64)] string[]? install = null,
        [Description("Ceph network (CIDR) when initializing.")] [MaxLength(64)] string? network = null,
        [Description("Nodes that get a monitor.")] [MaxLength(64)] string[]? monitors = null,
        [Description("Nodes that get a manager.")] [MaxLength(64)] string[]? managers = null,
        [Description(Disks)] [MaxLength(64)] string[]? disks = null,
        [Description("Create the first pool.")] bool createPool = false,
        [Description(Ignore)] bool ignoreConsistency = false, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephSetup, dc => dc.Name, async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Ceph, dc.Name), await setup.StartAsync(dc.Id, new CephSetupRequest
            {
                Install = Names(install), Network = Blank(network), Monitors = Names(monitors), Managers = Names(managers), Disks = DiskRefs(disks ?? []),
                CreatePool = createPool, IgnoreConsistency = ignoreConsistency
            }, gate.User, ct)), ct, DisksRefusal(disks ?? []));

    [McpServerTool(Name = "clean_ceph_alerts", Title = "Clean the Ceph alerts", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Archive the recent daemon crashes and mute the past events shown by get_ceph_alerts (ids and codes from it); an active alert is never " +
                 "hidden. Returns what is left." + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.CleanAlertsAsync))]
    public Task<string> CleanCephAlertsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Crash ids to archive.")] [MaxLength(200)] string[]? ids = null,
        [Description("Event codes to mute.")] [MaxLength(50)] string[]? codes = null, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephAlerts, dc => string.Join(' ', Names(ids).Concat(Names(codes)).Order(StringComparer.Ordinal)) is { Length: > 0 } all
            ? all
            : dc.Name, async dc =>
            InfraMcpRules.CephAlertsCleaned(await setup.CleanAlertsAsync(dc.Id, new CephAlertsCleanRequest { Ids = Names(ids), Codes = Names(codes) }, gate.User, ct),
                InfraMcpRules.DefaultLimit), ct);

    [McpServerTool(Name = "repair_ceph", Title = "Repair a Ceph consistency issue", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Repair one issue found by get_ceph_consistency (ceph.conf, folder, monitor or manager), checked again." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RepairAsync))]
    public Task<string> RepairCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Issue id from get_ceph_consistency.")] [Required] [MaxLength(200)] string issueId, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephRepair, _ => issueId.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Ceph, dc.Name), await setup.RepairAsync(dc.Id, new CephRepairRequest { IssueId = issueId.Trim() }, gate.User, ct)), ct);

    [McpServerTool(Name = "sites_ceph", Title = "Spread Ceph across sites", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Set the site of each node in the CRUSH map, then spread the pool copies between sites (rule created, rule and copies of each pool)." +
                 Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.SitesAsync))]
    public Task<string> SitesCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Each node as node=site or node=site/zone (node= for no site).")] [Required] [MaxLength(64)] string[] nodes,
        [Description("Spread the pool copies between sites (default true).")] bool spreadPools = true,
        [Description("Four copies (two per site) instead of two.")] bool fourCopies = false, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephSites, _ => InfraMcpRules.CephSitesName(Sites(nodes), spreadPools, fourCopies), async dc =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Ceph, dc.Name),
                    await setup.SitesAsync(dc.Id, new CephSitesRequest { Nodes = Sites(nodes), SpreadPools = spreadPools, FourCopies = fourCopies }, gate.User, ct)), ct,
            nodes.Any(n => InfraMcpRules.CephSite(n) is null) ? Messages.Mcp_SCeph_SitesInvalid : null);

    [McpServerTool(Name = "align_ceph", Title = "Align the Ceph version of a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Bring the Ceph of a node that lags behind to the cluster version, daemons restarted one by one." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.AlignAsync))]
    public Task<string> AlignCephAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephAlign, _ => node.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Node, node.Trim()), await setup.AlignAsync(dc.Id, new CephAlignRequest { Node = node.Trim() }, gate.User, ct)), ct);

    [McpServerTool(Name = "restart_ceph_node", Title = "Restart the Ceph daemons of a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Restart the Ceph daemons of a node one by one, each only when Ceph agrees; active MDS handed to a standby first." + Job + Arming)]
    [McpMirror(typeof(CephSetupController), nameof(CephSetupController.RestartNodeAsync))]
    public Task<string> RestartCephNodeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        GestureAsync(datacenter, TokenArmingRules.CephNodeRestart, _ => node.Trim(), async dc =>
            InfraMcpRules.EcrJob(F(Messages.Mcp_SCeph_Node, node.Trim()), await setup.RestartNodeAsync(dc.Id, new CephRestartRequest { Node = node.Trim() }, gate.User, ct)), ct);

    // ------------------------------------------------------------------ commun

    /// <summary>Action on an OSD: its name (osd.N) in the request, then the service's job.</summary>
    private Task<string> OsdAsync(string datacenter, int osdId, string gesture, Func<DatacenterDto, Task<JobDto>> act, CancellationToken ct,
        string? refusal = null, [CallerMemberName] string method = "") =>
        GestureAsync(datacenter, gesture, _ => CephSetupRules.OsdName(osdId),
            async dc => InfraMcpRules.EcrJob(CephSetupRules.OsdName(osdId), await act(dc)), ct, refusal, method);

    /// <summary>Disks "nœud:/dev/sdX" given to the tool (those of an invalid form are refused beforehand by <see cref="DisksRefusal" />).</summary>
    private static IReadOnlyList<CephDiskRef> DiskRefs(string[] disks) => [.. disks.Select(InfraMcpRules.CephDisk).OfType<CephDiskRef>()];

    /// <summary>Refusal of a disk of invalid form, traced after the checks; null if all are "nœud:/dev/sdX".</summary>
    private static string? DisksRefusal(string[] disks) =>
        disks.Where(d => InfraMcpRules.CephDisk(d) is null).ToList() is { Count: > 0 } wrong ? F(Messages.Mcp_SCeph_DiskInvalid, string.Join(", ", wrong)) : null;

    private static IReadOnlyList<CephSiteAssignment> Sites(string[] nodes) => [.. nodes.Select(InfraMcpRules.CephSite).OfType<CephSiteAssignment>()];

    /// <summary>Action that launches an operation (Proxmox task or job): the common sentence, the task or job to follow.</summary>
    private static async Task<string> OperationAsync(string format, string? what, Func<Task<OperationResult>> act) =>
        InfraMcpRules.Operation(F(format, what), await act());

    private Task<string> GestureAsync(string datacenter, string gesture, Func<DatacenterDto, string> name, Func<DatacenterDto, Task<string>> act,
        CancellationToken ct, string? refusal = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, () => GestureCoreAsync(datacenter, gesture, name, act, refusal, method, ct));

    /// <summary>
    ///     Checks of the mirrored action (whole datacenter), refusal before any call traced (retyped name, invalid value), then arming (object
    ///     named in the request, or the link to click) and the screen's service.
    /// </summary>
    private async Task<string> GestureCoreAsync(string datacenter, string gesture, Func<DatacenterDto, string> name, Func<DatacenterDto, Task<string>> act,
        string? refusal, string method, CancellationToken ct)
    {
        var dc = await CheckedAsync(gate, GetType(), method, datacenter, ct);
        if (refusal is not null)
            throw await RefusedAsync(gate, GetType(), method, refusal);
        return await ArmedAsync(gate, inventory, GetType(), method, dc, gesture, name(dc), () => act(dc), ct);
    }

    private static IReadOnlyList<string> Names(string[]? items) =>
        [.. (items ?? []).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal)];

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
