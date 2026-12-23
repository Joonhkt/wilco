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
///     MCP tools "Reads: VMs and CTs": addresses, file systems, metrics, startup, CPU, limits, network cards, firewall,
///     migration plan, lock, Proxmox tasks and choices of a VM's page, then the reads of the creation of a VM. Reads only:
///     each tool takes over the checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectVm2McpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    INewVmService newVms,
    IInfraScope scope,
    IResourceScope resources,
    ILogger<LectVm2McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string VmIdHelp = InfraMcpTools.VmIdHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";

    [McpServerTool(Name = "get_guest_addresses", Title = "Get the addresses of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Known IP addresses of a VM or container: interface, address, family and where it was read from (agent, configuration).")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetAddressesAsync))]
    public Task<string> GetGuestAddressesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetKnownAddressesAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_file_systems", Title = "Get the file systems of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("File systems of a VM read by the QEMU agent: mount point, type, disk, used and total.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetFileSystemsAsync))]
    public Task<string> GetGuestFileSystemsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetFileSystemsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_rrd", Title = "Get the measures of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("CPU, RAM, network and disk measures of a VM over a period (hour, day, week, month, year): the most recent points.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetRrdAsync))]
    public Task<string> GetGuestRrdAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Period.")] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "hour",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectRecent(await guests.GetRrdAsync(dc, vmId, timeframe, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_startup", Title = "Get the start options of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Start at boot, start order, up and down delays of a VM or container.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetStartupAsync))]
    public Task<string> GetGuestStartupAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetStartupAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_cpu_type", Title = "Get the CPU type of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("CPU type of a VM and the types its datacenter accepts.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetCpuTypeAsync))]
    public Task<string> GetGuestCpuTypeAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetCpuTypeAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_io_limits", Title = "Get the disk limits of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Disk throughput and IOPS limits of each disk of a VM.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetIoLimitsAsync))]
    public Task<string> GetGuestIoLimitsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetIoLimitsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_nic_link", Title = "Get the link of a network card", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Link state of one network card of a VM (key such as net0), the addresses it holds and the VMs in conflict I can see.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetNicLinkAsync))]
    public Task<string> GetGuestNicLinkAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Network card key, e.g. net0.")] [Required] [MaxLength(16)] string key,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await NicLinkAsync(dc, vmId, key.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_pool_tags_options", Title = "Get the pool and tag choices of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Pools and tags a VM can take, for the pool and tags change.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetPoolTagsOptionsAsync))]
    public Task<string> GetGuestPoolTagsOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await newVms.GetPoolTagsOptionsAsync(dc, Capabilities.VmConfig, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_iso_choices", Title = "Get the ISO choices of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("ISO files a VM can mount in its drive, with storage and size.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetIsoChoicesAsync))]
    public Task<string> GetGuestIsoChoicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(ResourceScopeRules.Isos(await guests.GetIsoChoicesAsync(dc, vmId, ct), resources.Of(Capabilities.VmConfig), dc, i => i.VolId),
            InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_clone_options", Title = "Get the clone choices of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Choices to clone a VM: nodes, storages, free VMID and name rules.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetCloneOptionsAsync))]
    public Task<string> GetGuestCloneOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await newVms.GetCloneOptionsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_firewall", Title = "Get the firewall of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall of a VM: options, rules and IP sets, as they are in Proxmox.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetFirewallAsync))]
    public Task<string> GetGuestFirewallAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetFirewallAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_firewall_log", Title = "Get the firewall log of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last lines of the firewall log of a VM: time, action and packet.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetFirewallLogAsync))]
    public Task<string> GetGuestFirewallLogAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectRecent(await guests.GetFirewallLogAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_migration_plan", Title = "Get the migration plan of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a migration of a VM needs: target nodes with their fit, local disks, online or offline and what blocks it.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetMigrationPlanAsync))]
    public Task<string> GetGuestMigrationPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(ResourceScopeRules.MigrationPlan(await guests.GetMigrationPlanAsync(dc, vmId, ct),
            resources.Of(Capabilities.VmMigrate), dc, resources.Of(Capabilities.Infrastructure)), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_disk_storages", Title = "Get the storages a disk can move to", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Storages the disks of a VM can be moved to, with type, space and shared or not.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetDiskStoragesAsync))]
    public Task<string> GetGuestDiskStoragesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(ResourceScopeRules.Storages(await guests.GetDiskTargetStoragesAsync(dc, vmId, ct), resources.Of(Capabilities.VmDisks), dc, s => s.Storage),
            InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_lock", Title = "Get the lock of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lock held on a VM (backup, snapshot, migrate...), who or what holds it and since when; nothing if it is not locked.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetLockAsync))]
    public Task<string> GetGuestLockAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await LockAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_guest_pve_tasks", Title = "List the Proxmox tasks of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent Proxmox tasks of a VM or container read from its node: type, user, start, end and status. See list_guest_tasks for the application's own history.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetTasksAsync))]
    public Task<string> ListGuestPveTasksAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(InfraMcpRules.ShownUpids(await scope.ScrubAsync(await guests.GetGuestTasksAsync(dc, vmId, ct), ct)), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_network_choices", Title = "Get the network choices of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Bridges, VNets, VLANs and firewall options a network card of a VM can take.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetNetworkChoicesAsync))]
    public Task<string> GetGuestNetworkChoicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
        {
            var all = await guests.GetNetworkChoicesAsync(dc, vmId, ct);
            return InfraMcpRules.LectGeneric(all with { Choices = await resources.NetworksAsync(Capabilities.VmConfig, dc, all.Choices, ct) }, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_guest_ha_groups", Title = "Get the HA choices of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("HA groups or affinity rules a VM can join and the HA state it has now.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetHaGroupsAsync))]
    public Task<string> GetGuestHaGroupsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetHaGroupsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "check_new_vm", Title = "Check a new VM before creating it", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Checks a planned VM on a datacenter: the address it would take on a VNet (last octet) and the free space on a node. Read only: nothing is created.")]
    [McpMirror(typeof(NewVmController), nameof(NewVmController.CheckAsync))]
    public Task<string> CheckNewVmAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("VNet name (optional).")] [MaxLength(64)] string? vnet = null,
        [Description("Last octet of the address (0 to skip).")] [Range(0, 255)] int octet = 0,
        [Description("Node name (optional).")] [MaxLength(64)] string? node = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.LectGeneric(await newVms.CheckAsync(dc, vnet, octet, node, Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_new_vm_helper_scripts", Title = "Get the helper scripts catalog", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Catalog of the community helper scripts a new container can be built from: name, type, description and resources.")]
    [McpMirror(typeof(NewVmController), nameof(NewVmController.HelperScriptsAsync))]
    public Task<string> GetNewVmHelperScriptsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.LectGeneric(await newVms.GetHelperScriptsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    private async Task<GuestNicLinkDto> NicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct)
    {
        var link = await guests.GetNicLinkAsync(datacenterId, vmId, key, ct);
        var seen = link.Conflicts.Where(c => scope.FunctionsOnGuest(datacenterId, c.VmId, c.Pool).Contains(Capabilities.Infrastructure)).ToList();
        return link with { Conflicts = [.. seen.Select(c => c with { Pool = null })], HiddenConflicts = link.Conflicts.Count - seen.Count };
    }

    private async Task<GuestLockDto?> LockAsync(string datacenterId, int vmId, CancellationToken ct) =>
        (await guests.GetLockAsync(datacenterId, vmId, ct))?.ToDto();
}
