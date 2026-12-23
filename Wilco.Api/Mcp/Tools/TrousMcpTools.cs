using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools of the last screen functions that did not have any. Version upgrade of a node (state, "Confirm", "Run":
///     preview then previewId, datacenter name typed, arming of the named node, like the screen) and of a Debian VM (offer, state, launch armed on
///     the snapshot, the packages and the restart of the VM), mandates of the calling key, Health items diagnosed all at once, immediate
///     run of a schedule, application packages. Each tool takes over the checks of its action (<see cref="McpMirrorAttribute" />)
///     and calls the screen's service; a 403/404 refusal from the service is traced under "MCP outil".
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class TrousMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IMaintenanceService maintenance,
    IGuestPackagesService packages,
    IApiTokenMandates mandates,
    IHealthFixService fixes,
    IActionPlannerService planner,
    IAppPackageService appPackages,
    IHttpContextAccessor http,
    ILogger<TrousMcpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string NodeHelp = "Node name.";
    private const string VmHelp = InfraMcpTools.VmIdHelp;
    private const string LimitHelp = "Lines at most in the answer (default 100).";
    private const string KeepHelp = "File names of the third-party repositories to keep for the new release (see the state); the others stay off.";
    private const string StoragesHelp = "Arrival storage per node, as node=storage (pve2=local-lvm), for the VMs with local disks to move; see the preview.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ version upgrade of a node

    [McpServerTool(Name = "get_node_major_upgrade", Title = "Get the major upgrade state of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Major upgrade of one node (PVE 8 to 9): versions, cluster prerequisites, pve8to9 result, third-party repositories, last validation still valid, blockers. Read-only.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.GetMajorAsync))]
    public Task<string> GetNodeMajorUpgradeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.NodeReport(await maintenance.GetMajorAsync(dc, node.Trim(), Gate.User, ct),
            InfraMcpRules.Limit(limit)), ct, node.Trim());

    [McpServerTool(Name = "validate_node_major_upgrade", Title = "Validate the major upgrade of a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The Validate step, required before start_node_major_upgrade, valid for a set time: maintenance checks and prerequisites read again; verdict and one line per check.")]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.ValidateMajorAsync))]
    public Task<string> ValidateNodeMajorUpgradeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(StoragesHelp)] [MaxLength(64)] string[]? arrivalStorages = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var storages = InfraMcpRules.ArrivalStorages(arrivalStorages) ?? throw new McpException(Messages.Mcp_Trous_BadStorages);
            return InfraMcpRules.NodeReport(await maintenance.ValidateMajorAsync(dc, node.Trim(),
                new NodeMajorUpgradeRequest { ArrivalStorages = storages }, Gate.User, ct), InfraMcpRules.Limit(limit));
        }, ct, node.Trim());

    [McpServerTool(Name = "start_node_major_upgrade", Title = "Upgrade a node to the next major version", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Upgrade a node to Proxmox VE 9 after validation. First call: state and previewId; then with it and the datacenter name as confirmName." + Arming)]
    [McpMirror(typeof(MaintenanceController), nameof(MaintenanceController.StartMajorAsync))]
    public Task<string> StartNodeMajorUpgradeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(KeepHelp)] [MaxLength(64)] string[]? keepRepos = null,
        [Description(StoragesHelp)] [MaxLength(64)] string[]? arrivalStorages = null,
        [Description("previewId of the state just shown, once the user agreed.")] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description("The datacenter name, typed by the user to confirm (never filled in by you). Needed with previewId.")] [MaxLength(64)] string? confirmName = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var host = node.Trim();
            var dc = await CheckedAsync(Gate, GetType(), nameof(StartNodeMajorUpgradeAsync), datacenter, ct, host);
            var storages = InfraMcpRules.ArrivalStorages(arrivalStorages)
                           ?? throw await RefusedAsync(Gate, GetType(), nameof(StartNodeMajorUpgradeAsync), Messages.Mcp_Trous_BadStorages);
            var keep = (keepRepos ?? []).Select(k => k?.Trim() ?? "").Where(k => k.Length > 0).ToList();
            return await RefusingAsync(Gate, GetType(), nameof(StartNodeMajorUpgradeAsync), async () =>
            {
                // The state re-read right now: what the person saw (versions, prerequisites, validation) must be what goes.
                var state = await maintenance.GetMajorAsync(dc.Id, host, Gate.User, ct);
                // The destination storages are part of what was seen: another choice requires a new preview.
                var id = InfraMcpRules.MajorPreviewId(dc.Id, host, state, keep, storages);
                if (!McpPreviewRules.Check(id, previewId))
                    return InfraMcpRules.PreviewAsk(id, !string.IsNullOrWhiteSpace(previewId), string.Join(Environment.NewLine,
                        new[] { InfraMcpRules.NodeReport(state, InfraMcpRules.Limit(limit)), InfraMcpRules.ArrivalStoragesLine(storages) }.OfType<string>()));
                if (!InfraMcpRules.ConfirmsObject(confirmName, dc.Name))
                    throw await RefusedAsync(Gate, GetType(), nameof(StartNodeMajorUpgradeAsync), Messages.Mcp_EcrInfra_NotConfirmed);
                var request = new NodeMajorUpgradeRequest { KeepRepos = keep, Confirm = dc.Name, ArrivalStorages = storages };
                return await ArmedAsync(Gate, inventory, GetType(), nameof(StartNodeMajorUpgradeAsync), dc, TokenArmingRules.MaintenanceMajor, host, async () =>
                    InfraMcpRules.EcrJob(F(Messages.Mcp_Trous_Major, host), await maintenance.StartMajorAsync(dc.Id, host, request, Gate.User, ct)), ct);
            });
        });

    // ------------------------------------------------------------------ version upgrade of a VM

    [McpServerTool(Name = "get_guest_dist_upgrade_offer", Title = "Get the major upgrade offer of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Whether a VM can be upgraded to the next major release of its Debian (the 'Upgrade version' button of its sheet) and from which to " +
                 "which release. Nothing is written.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.GetDistOfferAsync))]
    public Task<string> GetGuestDistUpgradeOfferAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.DistOffer(await packages.GetDistOfferAsync(dc, vmId, ct)), ct);

    [McpServerTool(Name = "get_guest_dist_upgrade", Title = "Get the major upgrade checks of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The Upgrade version window of a Debian VM: releases, checks read inside the VM, third-party repositories and proposal, snapshot first, blockers. Nothing is written.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.GetDistUpgradeAsync))]
    public Task<string> GetGuestDistUpgradeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.NodeReport(await packages.GetDistUpgradeAsync(dc, vmId, Gate.User, ct),
            InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "start_guest_dist_upgrade", Title = "Upgrade a VM to the next Debian release", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Upgrade a Debian VM to its next release (snapshot first); a job. The user types the VM name as confirmName." + Arming)]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.StartDistUpgradeAsync))]
    public Task<string> StartGuestDistUpgradeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("The VM name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(128)] string confirmName,
        [Description(KeepHelp)] [MaxLength(64)] string[]? keepRepos = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), nameof(StartGuestDistUpgradeAsync));
            var dc = await Gate.DatacenterAsync(datacenter, ct, tool);
            await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(StartGuestDistUpgradeAsync)), new McpTarget(dc.Id, vmId), tool, true, ct);
            // Mandatory snapshot and restart: their rights on the VM too, like the API action (VM by VM).
            await Gate.CheckAsync(new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.CreateSnapshotAsync)), new McpTarget(dc.Id, vmId), tool, false, ct);
            await Gate.CheckAsync(new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.PowerAsync)), new McpTarget(dc.Id, vmId), tool, false, ct);
            var guest = await Gate.GuestAsync(dc.Id, vmId, ct);
            if (!InfraMcpRules.Confirms(guest.Guest.Name, vmId, confirmName))
                throw await RefusedAsync(Gate, GetType(), nameof(StartGuestDistUpgradeAsync), Messages.Error_Mcp_NotConfirmed);
            var request = new DistUpgradeRequest
            {
                Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId, Name = guest.Guest.Name }],
                KeepRepos = [.. (keepRepos ?? []).Select(k => k?.Trim() ?? "").Where(k => k.Length > 0)],
                Confirm = guest.Guest.Name
            };
            var inputs = http.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context) : null;
            List<McpGesture> gestures =
            [
                new(guest.Datacenter, TokenArmingRules.Packages, vmId), new(guest.Datacenter, TokenArmingRules.Snapshot, vmId),
                new(guest.Datacenter, TokenArmingRules.Reboot, vmId)
            ];
            return await Gate.RunArmedAsync(gestures, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_Trous_DistUpgrade, guest.Guest.Name), await packages.StartDistUpgradeAsync(request, Gate.User, ct, inputs)), ct);
        });

    // ------------------------------------------------------------------ mandates of the key

    [McpServerTool(Name = "list_key_mandates", Title = "List the mandates of my key", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Mandates of the calling key: what it may do alone, on which object group, until when, uses, and what a new mandate could offer. A mandate is given by a person.")]
    [McpMirror(typeof(ApiTokenMandatesController), nameof(ApiTokenMandatesController.ListAsync))]
    public Task<string> ListKeyMandatesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var tokenId = Gate.User.TokenId ?? throw new McpException(Messages.Mcp_Trous_NoKey);
            // Name and number of the key at the top (the generic rendering masks any "token" field).
            var list = await mandates.ListAsync(tokenId, Gate.User, ct);
            return F(Messages.Mcp_Trous_KeyHead, list.TokenId, list.TokenName) + Environment.NewLine + InfraMcpRules.NodeReport(
                new { list.Mandates, list.Uses, list.Gestures, list.Groups, list.DefaultDays, list.MaxDays }, InfraMcpRules.Limit(limit));
        }, ct);

    // ------------------------------------------------------------------ Health

    [McpServerTool(Name = "get_health_fix_rows", Title = "Diagnose the health items of a block", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Light diagnoses of the items of one get_health block (datacenter or PBS) in one call: cause and Fix gesture per item; heavy ones: diagnose_health_point. Read-only.")]
    [McpMirror(typeof(HealthController), nameof(HealthController.DiagnoseRowsAsync))]
    public Task<string> GetHealthFixRowsAsync([Description("target of the block (get_health).")] [Required] [MaxLength(64)] string target,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var block = target.Trim();
            await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(GetHealthFixRowsAsync)), new McpTarget(block), McpMirrors.ToolName(GetType(), nameof(GetHealthFixRowsAsync)), false, ct);
            var onPbs = await Gate.IsPbsTargetAsync(block, ct);
            return InfraMcpRules.Lines(await fixes.DiagnoseRowsAsync(Gate.User, block, ct), row => InfraMcpRules.HealthFixRow(row, onPbs), InfraMcpRules.Limit(limit));
        });

    // ------------------------------------------------------------------ planificateur

    [McpServerTool(Name = "run_planner_now", Title = "Run a schedule now", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Run a planner schedule now, in my name; the user types its name as confirmName. Returns the job." + Arming)]
    [McpMirror(typeof(ActionPlannerController), nameof(ActionPlannerController.RunNowAsync))]
    public Task<string> RunPlannerNowAsync([Description("Schedule id (see list_planner).")] [Range(1, int.MaxValue)] int id,
        [Description("The schedule name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(200)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), nameof(RunPlannerNowAsync));
            await Gate.CheckAsync(McpMirrors.Of(GetType(), nameof(RunPlannerNowAsync)), new McpTarget(""), tool, true, ct);
            ActionScheduleDto schedule;
            try
            {
                schedule = await planner.GetAsync(id, ct);
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await Gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }

            if (!InfraMcpRules.ConfirmsObject(confirmName, schedule.Name))
                throw await RefusedAsync(Gate, GetType(), nameof(RunPlannerNowAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            var dc = await Gate.DatacenterAsync(schedule.DatacenterId, ct, tool);
            var inputs = http.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context) : null;
            return await ArmedAsync(Gate, inventory, GetType(), nameof(RunPlannerNowAsync), dc, TokenArmingRules.PlannerRun, schedule.Name, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_Trous_PlannerRun, schedule.Name), await planner.RunNowAsync(id, Gate.User, inputs, ct)), ct);
        });

    // ------------------------------------------------------------------ paquets d'application

    [McpServerTool(Name = "list_app_packages", Title = "List the application packages", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Application packages of Settings > Clients, withdrawn ones included: id, address, expected SHA-256, name, version, systems, checked date, " +
                 "who added it, withdrawn or not.")]
    [McpMirror(typeof(AppPackagesController), nameof(AppPackagesController.GetAllAsync))]
    public Task<string> ListAppPackagesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await appPackages.GetAllAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "add_app_package", Title = "Add an application package", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Register an application package: archive downloaded, SHA-256 checked, sheet read; then offered for client environments. Nothing is installed.")]
    [McpMirror(typeof(AppPackagesController), nameof(AppPackagesController.AddAsync))]
    public Task<string> AddAppPackageAsync([Description("Download address of the archive (https).")] [Required] [MaxLength(2048)] string url,
        [Description("Expected SHA-256 of the archive, 64 hexadecimal characters.")] [Required] [MaxLength(64)] string sha256, CancellationToken ct = default) =>
        ReadAsync(() => RefusingAsync(Gate, GetType(), nameof(AddAppPackageAsync), async () =>
        {
            var added = await appPackages.AddAsync(new AppPackageRequest { Url = url.Trim(), Sha256 = sha256.Trim() }, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_Trous_AppPackage, added.Manifest.Name + " " + added.Manifest.Version), InfraMcpRules.Describe(added, InfraMcpRules.MaxLimit));
        }), ct);

    [McpServerTool(Name = "verify_app_package", Title = "Verify an application package", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Download the archive of a registered package again and compare its SHA-256: matching, the package is offered again; different, it is " +
                 "withdrawn. Returns the package read again.")]
    [McpMirror(typeof(AppPackagesController), nameof(AppPackagesController.VerifyAsync))]
    public Task<string> VerifyAppPackageAsync([Description("Package id (see list_app_packages).")] [Range(1, long.MaxValue)] long id, CancellationToken ct = default) =>
        ReadAsync(() => RefusingAsync(Gate, GetType(), nameof(VerifyAppPackageAsync), async () =>
        {
            var checkedPackage = await appPackages.VerifyAsync(id, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_Trous_AppPackage, checkedPackage.Manifest.Name + " " + checkedPackage.Manifest.Version),
                InfraMcpRules.Describe(checkedPackage, InfraMcpRules.MaxLimit));
        }), ct);

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
