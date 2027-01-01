using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: VMs and CTs": bulk actions (reads), bulk CPU, deleted VMs, Docker, content of a
///     backup, Defender, package updates, leftovers of a VM, services and vulnerabilities. Reads only: each tool takes over the
///     checks of an API action (<see cref="McpMirrorAttribute" />) and calls the same service; the VMs of a bulk action go through
///     the same scope as the API.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectVm1McpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    ICpuBulkService cpuBulk,
    IGuestRemainsService remains,
    IDockerService docker,
    IGuestDefenderService defender,
    IGuestPackagesService packages,
    IGuestServicesService services,
    IVulnerabilityService vulnerabilities,
    IInfraScope scope,
    IAccessContext access,
    ILogger<LectVm1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string VmIdHelp = InfraMcpTools.VmIdHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string VmIdsHelp = "VM or container numbers (VMID) of the same datacenter, at most 100.";

    [McpServerTool(Name = "get_bulk_snapshot_last_plan", Title = "Plan the last snapshot of several VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Last snapshot of each listed VM of a datacenter, and the VMs left aside (no snapshot, template), for the bulk revert or delete. Read only: nothing is changed.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkSnapshotLastPlanAsync))]
    public Task<string> GetBulkSnapshotLastPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdsHelp)] [Required] [MinLength(1)] [MaxLength(100)] int[] vmIds,
        [Description("What the plan is for.")] [AllowedValues("Rollback", "RollbackDelete", "Delete")] string action = "Rollback",
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var allowed = await AllowedAsync(Capabilities.VmSnapshots, dc, vmIds, ct);
            return InfraMcpRules.LectGeneric(await guests.PlanSnapshotLastAsync(allowed, Enum.Parse<SnapshotLastAction>(action), ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_bulk_migration_targets", Title = "Get the target nodes of a bulk migration", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Nodes of a datacenter a bulk migration can target: name, online, RAM used and total. Needs the migration right on at least one of the listed VMs.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetMigrationTargetsAsync))]
    public Task<string> GetBulkMigrationTargetsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdsHelp)] [Required] [MinLength(1)] [MaxLength(100)] int[] vmIds,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            await AllowedAsync(Capabilities.VmMigrate, dc, vmIds, ct);
            return InfraMcpRules.LectGeneric(await guests.GetMigrationNodesAsync(dc, ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_node_ram_reduction", Title = "Get the RAM that can be reduced on a node", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Running VMs of a node I can configure: RAM used over 30 days and the proposed RAM (peak plus margin; nothing without enough days of data). Read only.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetRamReductionAsync))]
    public Task<string> GetNodeRamReductionAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
            InfraMcpRules.LectGeneric(await guests.GetRamReductionAsync(dc, node.Trim(), await AllowedNodeGuestsAsync(dc, node.Trim(), ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_node_io_load", Title = "Get the busiest VMs of a node on disk", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The five VMs that read and write the most on a node over the last hour (the I/O wait point of Health), among those I can configure. Read only.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetNodeIoLoadAsync))]
    public Task<string> GetNodeIoLoadAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
            InfraMcpRules.LectGeneric(await guests.GetNodeIoLoadAsync(dc, node.Trim(), await AllowedNodeGuestsAsync(dc, node.Trim(), ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cpu_bulk_context", Title = "Get the VMs and CPU types for a bulk CPU change", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("QEMU VMs of a datacenter and the CPU types all its nodes accept, the starting point of a bulk CPU change.")]
    [McpMirror(typeof(CpuBulkController), nameof(CpuBulkController.ContextAsync))]
    public Task<string> GetCpuBulkContextAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.LectGeneric(await cpuBulk.ContextAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_deleted_guests", Title = "List the deleted VMs that still have a backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Deleted VMs of a datacenter with a backup left: last known name, deletion (journal), last backup and the one to restore. 'refresh' reads the backups again.")]
    [McpMirror(typeof(DeletedGuestsController), nameof(DeletedGuestsController.ListAsync))]
    public Task<string> ListDeletedGuestsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Read the backups again (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.LectGeneric(await remains.ListDeletedAsync(dc, refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_overview", Title = "Get the Docker overview", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Docker hosts connected to the application (state, CPU, RAM), the candidate VMs, the stacks folder and the public key of the application. Never a private key.")]
    [McpMirror(typeof(DockerController), nameof(DockerController.GetAsync))]
    public Task<string> GetDockerOverviewAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.LectGeneric(await docker.GetOverviewAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "search_docker_containers", Title = "Search the Docker containers of all hosts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Docker containers of all the connected hosts I can see, from the last reading: datacenter, VM, container, stack, image, running or not.")]
    [McpMirror(typeof(DockerController), nameof(DockerController.ContainersAsync))]
    public Task<string> SearchDockerContainersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.LectGeneric(await docker.SearchAsync(Gate.User, null, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_host", Title = "Get the Docker connection of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Docker connection of one VM: address, port, user, stacks folder, state, CPU and RAM, last check and error. Never the private key.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.GetAsync))]
    public Task<string> GetDockerHostAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await docker.GetHostAsync(dc, vmId, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "check_docker_host_updates", Title = "Check the image updates of a Docker host", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Reads the registries for the Docker stacks of a VM that have a newer image: containers, stacks and the updatable stacks. Read only, nothing is pulled.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.CheckUpdatesAsync))]
    public Task<string> CheckDockerHostUpdatesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await docker.CheckUpdatesAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_stack_files", Title = "Get the files of a Docker stack", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Compose file of a Docker stack of a VM (first lines) and the names of the variables of its .env file; the values of the .env file are never shown.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.GetFilesAsync))]
    public Task<string> GetDockerStackFilesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Stack name.")] [Required] [MaxLength(128)] string stack,
        [Description("Maximum number of compose lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.DockerStackFiles(await docker.GetFilesAsync(dc, vmId, stack.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_stack_previous", Title = "Get the previous version of a Docker stack", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Services and images kept before the last update of a Docker stack (what 'revert' would pin), with date and person; nothing if none.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.GetPreviousAsync))]
    public Task<string> GetDockerStackPreviousAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Stack name.")] [Required] [MaxLength(128)] string stack,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await docker.GetPreviousAsync(dc, vmId, stack.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_docker_host_disk", Title = "Get the Docker disk use of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Disk used by Docker on a VM by family (images, containers, volumes, build cache) and the total, or the reason it cannot be read. Read only.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.DiskAsync))]
    public Task<string> GetDockerHostDiskAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await docker.DiskAsync(dc, vmId, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_docker_stack_applied", Title = "Get the last applied compose file of a stack", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Compose file applied last on a Docker stack of a VM (first lines), with the date and the person who applied it.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.GetAppliedAsync))]
    public Task<string> GetDockerStackAppliedAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Stack name.")] [Required] [MaxLength(128)] string stack,
        [Description("Maximum number of compose lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.DockerApplied(await docker.GetAppliedAsync(dc, vmId, stack.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_backup_volume_content", Title = "Get the configuration saved in a backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a backup of a VM holds: name, CPU, RAM, OS type, disks and network cards, read from the backup file (volume id from list_guest_backups).")]
    [McpMirror(typeof(GuestBackupVolumesController), nameof(GuestBackupVolumesController.ContentAsync))]
    public Task<string> GetGuestBackupVolumeContentAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup volume id, e.g. nas:backup/vzdump-qemu-101-....")] [Required] [MaxLength(512)] string volId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await guests.GetBackupContentAsync(dc, vmId, volId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_guest_defender", Title = "Get the Defender state of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Microsoft Defender state of a Windows VM: protection on or off, tamper protection and the problem if it cannot be read.")]
    [McpMirror(typeof(GuestDefenderController), nameof(GuestDefenderController.GetAsync))]
    public Task<string> GetGuestDefenderAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await defender.GetAsync(dc, vmId, Gate.User, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_guest_packages_plan", Title = "Plan a package update of several VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Plan of a package update for the listed VMs of a datacenter: for each VM what would be updated, the snapshot name and the default auto-delete. Read only: use update_guest_packages to run it.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.PlanAsync))]
    public Task<string> GetGuestPackagesPlanAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdsHelp)] [Required] [MinLength(1)] [MaxLength(100)] int[] vmIds,
        [Description("Only these packages (optional).")] [MaxLength(50)] string[]? packagesToUpdate = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            var allowed = await AllowedAsync(Capabilities.Infrastructure, dc, vmIds, ct);
            var request = new GuestPackagesPlanRequest { Targets = allowed, Packages = [.. packagesToUpdate?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()) ?? []] };
            return InfraMcpRules.LectGeneric(await packages.PlanAsync(request, ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_guest_packages_job", Title = "Get a package update job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Result of a package update job per VM (updated, failed, snapshot kept) and its automatic snapshot deletions, among the VMs I can see.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.GetJobAsync))]
    public Task<string> GetGuestPackagesJobAsync([Description("Job id returned by update_guest_packages.")] [Required] [MaxLength(64)] string jobId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var job = await packages.GetJobAsync(jobId.Trim(), ct);
            if (job.Guests.Count > 0 || job.AutoDeletes.Count > 0)
            {
                var (allowed, _) = await scope.SplitAsync(Capabilities.Infrastructure,
                    [.. job.Guests.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })
                        .Concat(job.AutoDeletes.Select(a => new GuestTarget { DatacenterId = a.DatacenterId, VmId = a.VmId }))
                        .DistinctBy(t => (t.DatacenterId, t.VmId))], ct);
                job = job with
                {
                    Guests = [.. job.Guests.Where(g => allowed.Any(a => a.DatacenterId == g.DatacenterId && a.VmId == g.VmId))],
                    AutoDeletes = [.. job.AutoDeletes.Where(g => allowed.Any(a => a.DatacenterId == g.DatacenterId && a.VmId == g.VmId))]
                };
            }

            return InfraMcpRules.LectGeneric(job, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "get_guest_remains", Title = "Get what is left of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What is left of a VM id: its backups, the backup and replication jobs that mention it, the HA resource, the client link and what could not be read. 'refresh' reads again.")]
    [McpMirror(typeof(GuestRemainsController), nameof(GuestRemainsController.GetAsync))]
    public Task<string> GetGuestRemainsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Read the backups again (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc =>
        {
            try
            {
                return InfraMcpRules.LectGeneric(await remains.GetAsync(dc, vmId, refresh, ct), InfraMcpRules.Limit(limit));
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
            {
                // The VM still exists: nothing to clean up is an answer, not an error.
                return ex.Message;
            }
        }, ct);

    [McpServerTool(Name = "get_guest_services", Title = "Get the services seen in a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Services (ports) seen in one VM at the last reading: address, OS, kernel, services, those gone, Docker projects. Nothing if it was never read.")]
    [McpMirror(typeof(GuestServicesController), nameof(GuestServicesController.Get))]
    public Task<string> GetGuestServicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, dc => Task.FromResult(InfraMcpRules.LectGeneric(services.GetGuest(dc, vmId), InfraMcpRules.Limit(limit))), ct);

    [McpServerTool(Name = "refresh_guest_services", Title = "Read the services of a VM again", ReadOnly = true, Idempotent = false, OpenWorld = false)]
    [Description("Reads the services (ports) of one VM now and returns them. Read only: nothing changes in the VM.")]
    [McpMirror(typeof(GuestServicesController), nameof(GuestServicesController.RefreshAsync))]
    public Task<string> RefreshGuestServicesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.LectGeneric(await services.RefreshGuestAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "list_guest_software_vulnerabilities", Title = "List the vulnerabilities of a VM, filtered", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Vulnerabilities of one VM as the table of its Software tab: filter by text, severity, exploited (KEV), fixable or package; sorted, paged; total and matching counts.")]
    [McpMirror(typeof(GuestSoftwareController), nameof(GuestSoftwareController.GetVulnerabilitiesAsync))]
    public Task<string> ListGuestSoftwareVulnerabilitiesAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Search text (CVE id, software, package).")] [MaxLength(100)] string? search = null,
        [Description("Only these severities.")] [MaxLength(5)] VulnerabilitySeverity[]? severity = null,
        [Description("Only the exploited ones (KEV).")] bool exploited = false,
        [Description("Only those with a fix.")] bool fixable = false,
        [Description("Sort key.")] VulnerabilitySort sort = VulnerabilitySort.Severity,
        [Description("Page number (default 1).")] [Range(1, 10000)] int page = 1,
        [Description("Rows per page (default 50, at most 500).")] [Range(1, 500)] int size = 50, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc =>
        {
            var query = new VulnerabilityTableQuery
            {
                Search = search, Severities = severity?.Distinct().ToList() ?? [], Exploited = exploited, Fixable = fixable, Sort = sort, Descending = true, Page = page, Size = size
            };
            var read = await vulnerabilities.GetGuestAsync(dc, vmId, ct);
            return InfraMcpRules.LectGeneric(VulnerabilityListRules.Page(VulnerabilityListRules.Rows(read), query), size);
        }, ct);

    /// <summary>The ticked VMs allowed for the function, like the API's bulk action (no refusal trace for a read); none allowed: the refusal of a single VM.</summary>
    private async Task<IReadOnlyList<GuestTarget>> AllowedAsync(string function, string datacenterId, int[] vmIds, CancellationToken ct)
    {
        var targets = guests.CheckBulkTargets([.. vmIds.Distinct().Select(id => new GuestTarget { DatacenterId = datacenterId, VmId = id })]);
        var (allowed, refused) = await scope.SplitAsync(function, targets, ct);
        return allowed.Count > 0 ? allowed : throw GuestScopeRefusals.Denied(refused);
    }

    /// <summary>Running VMs of the node that the person can configure: null when they configure the whole datacenter, like the API action.</summary>
    private async Task<IReadOnlyCollection<int>?> AllowedNodeGuestsAsync(string datacenterId, string node, CancellationToken ct)
    {
        if (access.Scope(Capabilities.VmConfig).CoversDatacenter(datacenterId))
            return null;
        var targets = await guests.RunningTargetsAsync(datacenterId, node, ct);
        IReadOnlyList<GuestTarget> allowed = [];
        IReadOnlyList<BulkPowerItemResult> refused = [];
        if (targets.Count > 0)
            (allowed, refused) = await scope.SplitAsync(Capabilities.VmConfig, targets, ct);
        if (allowed.Count > 0)
            return [.. allowed.Select(t => t.VmId)];
        throw GuestScopeRefusals.NodeDenied(refused);
    }
}
