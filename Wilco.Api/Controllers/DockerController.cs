using Entities.Resources;
using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Docker page: wilco's Docker public key, connected hosts and VMs where Docker was seen (caller's scope).</summary>
[ApiController]
[Route("api/docker")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class DockerController(IDockerService docker, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Public key (empty until a connection has created it), hosts and VMs to connect. A read creates nothing.</summary>
    /// <response code="200">Overview.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<DockerOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerOverviewDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<DockerOverviewDto>.Ok(await docker.GetOverviewAsync(users.Current, ct)));

    /// <summary>wilco's Docker key, created (and audited) at the first connection of a host, by whoever can connect.</summary>
    /// <response code="200">Public key and fingerprint.</response>
    [HttpPost("key")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<DockerOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerOverviewDto>>> KeyAsync(CancellationToken ct) =>
        Ok(ApiResponse<DockerOverviewDto>.Ok(await docker.EnsureKeyAsync(users.Current, ct)));

    /// <summary>Containers of the connected hosts in scope (last reading): global search.</summary>
    /// <response code="200">Containers.</response>
    [HttpGet("containers")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DockerSearchItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DockerSearchItemDto>>>> ContainersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DockerSearchItemDto>>.Ok(await docker.SearchAsync(users.Current, null, ct)));
}

/// <summary>
///     A Docker host (a VM): SSH connection, reading of containers and stacks, actions (jobs, arming, audit), files of a stack,
///     logs and terminal (single-use sessions, WebSocket /api/docker/ws/{session}).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/docker")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class DockerHostController(IDockerService docker, ICurrentUserAccessor users, IArmingService arming, IInventoryService inventory) : ControllerBase
{
    /// <summary>Connection of the host (never the private key).</summary>
    /// <response code="200">Connection.</response>
    /// <response code="404">VM not connected.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostDto>>> GetAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DockerHostDto>.Ok(await docker.GetHostAsync(datacenterId, vmId, ct)));

    /// <summary>Containers and stacks: the last background reading (refresh=false) or read right away over SSH; a failure is returned in Error.</summary>
    /// <response code="200">Reading.</response>
    [HttpGet("read")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostReadDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostReadDto>>> ReadAsync(string datacenterId, int vmId, [FromQuery] bool refresh = true,
        CancellationToken ct = default) =>
        Ok(ApiResponse<DockerHostReadDto>.Ok(await docker.ReadAsync(datacenterId, vmId, refresh, ct)));

    /// <summary>Looks for updates of the host's images: local and registry digests, nothing is pulled or restarted; affected stacks in UpdatableStacks.</summary>
    /// <response code="200">Host reading with the result of the search.</response>
    [HttpGet("updates")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostReadDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostReadDto>>> CheckUpdatesAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DockerHostReadDto>.Ok(await docker.CheckUpdatesAsync(datacenterId, vmId, ct)));

    /// <summary>Connects the VM (or changes its connection) then tries it; audited.</summary>
    /// <response code="200">Connection, with the outcome of the trial.</response>
    /// <response code="400">Invalid address, account, port or folder.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostDto>>> SaveAsync(string datacenterId, int vmId, [FromBody] DockerHostRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DockerHostDto>.Ok(await docker.SaveHostAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>Tries a connection before saving it ("docker version", stacks, fingerprint); nothing is retained.</summary>
    /// <response code="200">Outcome of the trial.</response>
    /// <response code="400">Invalid address, account, port or folder.</response>
    [HttpPost("try")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerTryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerTryDto>>> TryAsync(string datacenterId, int vmId, [FromBody] DockerHostRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DockerTryDto>.Ok(await docker.TryHostAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>
    ///     Is installing the key through the guest agent possible? (default path of the connection): responding QEMU agent, Linux VM,
    ///     maintenance SSH key on its node, <paramref name="address" /> an IP of this VM; otherwise the reason, in one line. Under the right to
    ///     connect a Docker host (an action of its own, never that of the free command).
    /// </summary>
    /// <response code="200">Ready, or the reason.</response>
    [HttpGet("agent")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerAgentProbeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerAgentProbeDto>>> ProbeAgentAsync(string datacenterId, int vmId, [FromQuery] string? address,
        CancellationToken ct) =>
        Ok(ApiResponse<DockerAgentProbeDto>.Ok(await docker.ProbeAgentAsync(datacenterId, vmId, address, ct)));

    /// <summary>
    ///     Installs wilco's key through the guest agent: the connection's fixed command (account created if missing, key in authorized_keys,
    ///     docker group), run as root in the VM through the node's SSH key; arming, audit (1654 and the command).
    /// </summary>
    /// <response code="200">Outcome of the installation (Error: the reason for a failure).</response>
    /// <response code="400">Invalid account, silent agent, Windows, node SSH key missing.</response>
    /// <response code="403">Datacenter locked (arming required).</response>
    [HttpPost("agent-key")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerTryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerTryDto>>> InstallKeyByAgentAsync(string datacenterId, int vmId, [FromBody] DockerAgentKeyRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<DockerTryDto>.Ok(await docker.InstallKeyByAgentAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>Tries the connection ("docker version"); retains the host fingerprint the first time.</summary>
    /// <response code="200">Connection, with the outcome of the trial.</response>
    [HttpPost("test")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostDto>>> TestAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DockerHostDto>.Ok(await docker.TestHostAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>Forgets the connection and the retained fingerprint; audited.</summary>
    /// <response code="200">Connection forgotten.</response>
    /// <response code="403">API key, and the production datacenter is not armed for it.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerHostDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerHostDto>>> ForgetAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        arming.RequireForKey(users.Current, await inventory.GetDatacenterAsync(datacenterId, ct));
        return Ok(ApiResponse<DockerHostDto>.Ok(await docker.ForgetHostAsync(datacenterId, vmId, users.Current, ct)));
    }

    /// <summary>Starts, stops or restarts a stack or a container: job, datacenter arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked (arming required).</response>
    [HttpPost("power")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.PowerVm)]
    [Function(Capabilities.VmPower, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> PowerAsync(string datacenterId, int vmId, [FromBody] DockerActionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.RunAsync(datacenterId, vmId, request, power: true, bulk: false, users.Current, ct)));

    /// <summary>Starts, stops or restarts several containers of the host (group action): one job, arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked (arming required).</response>
    [HttpPost("bulk-power")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.PowerVm)]
    [Function(Capabilities.VmPower, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkPowerAsync(string datacenterId, int vmId, [FromBody] DockerActionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.RunAsync(datacenterId, vmId, request, power: true, bulk: true, users.Current, ct)));

    /// <summary>Updates (pull then up -d) or deletes (down, rm -f; name typed again) a stack or a container: job, arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked (arming required).</response>
    [HttpPost("change")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ChangeAsync(string datacenterId, int vmId, [FromBody] DockerActionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.RunAsync(datacenterId, vmId, request, power: false, bulk: false, users.Current, ct)));

    /// <summary>Updates or deletes several containers of the host (group action; count typed again to delete): one job, arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked (arming required).</response>
    [HttpPost("bulk-change")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkChangeAsync(string datacenterId, int vmId, [FromBody] DockerActionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.RunAsync(datacenterId, vmId, request, power: false, bulk: true, users.Current, ct)));

    /// <summary>New stack: folder, compose.yaml and .env validated, started in a job whose output can be followed; arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Name or files refused.</response>
    /// <response code="409">The stack already exists.</response>
    [HttpPost("stacks")]
    [EnableRateLimiting("strict")]
    // Root in the guest (privileged stack, "/" mounted, docker exec): "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateStackAsync(string datacenterId, int vmId, [FromBody] NewStackRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.CreateStackAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>compose.yaml read from an http(s) address (git repository, "raw" link), for the creation window.</summary>
    /// <response code="200">Content.</response>
    /// <response code="400">Address refused or file too large.</response>
    [HttpPost("compose-url")]
    [EnableRateLimiting("strict")]
    // Root in the guest (privileged stack, "/" mounted, docker exec): "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<ComposeUrlDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ComposeUrlDto>>> ComposeUrlAsync(string datacenterId, int vmId, [FromBody] ComposeUrlRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ComposeUrlDto>.Ok(await docker.FetchComposeAsync(datacenterId, vmId, request.Url, ct)));

    /// <summary>compose.yaml and .env of a stack (the .env may contain secrets: "Configuration" function).</summary>
    /// <response code="200">Files.</response>
    [HttpGet("stacks/{stack}/files")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerStackFilesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerStackFilesDto>>> GetFilesAsync(string datacenterId, int vmId, string stack, CancellationToken ct) =>
        Ok(ApiResponse<DockerStackFilesDto>.Ok(await docker.GetFilesAsync(datacenterId, vmId, stack, users.Current, ct)));

    /// <summary>Saves compose.yaml and .env after "docker compose config"; arming, audit.</summary>
    /// <response code="200">Saved.</response>
    /// <response code="400">Refused by docker compose config (output in the detail).</response>
    [HttpPut("stacks/{stack}/files")]
    [EnableRateLimiting("strict")]
    // Root in the guest (privileged stack, "/" mounted, docker exec): "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerStackFilesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerStackFilesDto>>> SaveFilesAsync(string datacenterId, int vmId, string stack,
        [FromBody] DockerStackFilesRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DockerStackFilesDto>.Ok(await docker.SaveFilesAsync(datacenterId, vmId, stack, request, users.Current, ct)));

    /// <summary>"Save and apply": checked, saved, then a job (images pulled, services restarted); arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Refused by docker compose config (output in the detail): nothing is saved or applied.</response>
    [HttpPost("stacks/{stack}/apply")]
    [EnableRateLimiting("strict")]
    // Root in the guest (privileged stack, "/" mounted, docker exec): "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, int vmId, string stack, [FromBody] DockerStackFilesRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.ApplyAsync(datacenterId, vmId, stack, request, users.Current, ct)));

    /// <summary>Images of a stack before its last update: what is needed to offer "Roll back to the previous version"; read-only.</summary>
    /// <response code="200">Services and kept images, or nothing.</response>
    [HttpGet("stacks/{stack}/previous")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerPreviousDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerPreviousDto>>> GetPreviousAsync(string datacenterId, int vmId, string stack, CancellationToken ct) =>
        Ok(ApiResponse<DockerPreviousDto>.Ok(await docker.GetPreviousAsync(datacenterId, vmId, stack, ct)));

    /// <summary>"Roll back to the previous version": the images from before the last update pinned, the services restarted; one job, arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="409">Nothing to restore for this stack.</response>
    [HttpPost("stacks/{stack}/revert")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RevertAsync(string datacenterId, int vmId, string stack, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.RevertAsync(datacenterId, vmId, stack, users.Current, ct)));

    /// <summary>Docker disk space of the host (<c>docker system df</c>): read-only.</summary>
    /// <response code="200">Bytes per family, or the reason for the failure.</response>
    [HttpGet("disk")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerDiskDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerDiskDto>>> DiskAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DockerDiskDto>.Ok(await docker.DiskAsync(datacenterId, vmId, ct)));

    /// <summary>"Clean up": untagged images and build cache deleted, never the volumes; one job, arming, audit.</summary>
    /// <response code="200">Job started.</response>
    [HttpPost("clean")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CleanAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.CleanAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>"Copy to another host": the original stack recreated on this host, one job; arming, audit.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="409">Name already taken on this host.</response>
    [HttpPost("stacks/copy")]
    [EnableRateLimiting("strict")]
    // Recreates a stack (.env, ports, volumes) on the destination VM: root in the guest, "VM command" function as for its creation.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CopyStackAsync(string datacenterId, int vmId, [FromBody] DockerStackCopyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await docker.CopyStackAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>Applied compose.yaml of a stack, kept by the API: the difference with the file in place.</summary>
    /// <response code="200">Applied compose (empty if it has never been seen).</response>
    [HttpGet("stacks/{stack}/applied")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerAppliedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerAppliedDto>>> GetAppliedAsync(string datacenterId, int vmId, string stack, CancellationToken ct) =>
        Ok(ApiResponse<DockerAppliedDto>.Ok(await docker.GetAppliedAsync(datacenterId, vmId, stack, users.Current, ct)));

    /// <summary>Live logs session of a stack or a container ("Console" function, since logs may contain secrets).</summary>
    /// <response code="200">Single-use session.</response>
    [HttpPost("logs")]
    // The WebSocket relay refuses a personal token: the session does not open either.
    [NotByToken(nameof(Messages.Error_ApiToken_NoShell))]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConsoleVm)]
    [Function(Capabilities.VmConsole, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerSessionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerSessionDto>>> LogsAsync(string datacenterId, int vmId, [FromBody] DockerSessionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DockerSessionDto>.Ok(await docker.OpenSessionAsync(datacenterId, vmId, request.Kind, request.Name, terminal: false, users.Current, ct)));

    /// <summary>Terminal session of a running container (docker exec -it); armed in production and audited.</summary>
    /// <response code="200">Single-use session.</response>
    [HttpPost("terminal")]
    // The WebSocket relay refuses a personal token: the session does not open either.
    [NotByToken(nameof(Messages.Error_ApiToken_NoShell))]
    [EnableRateLimiting("strict")]
    // Root in the guest (privileged stack, "/" mounted, docker exec): "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DockerSessionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DockerSessionDto>>> TerminalAsync(string datacenterId, int vmId, [FromBody] DockerSessionRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<DockerSessionDto>.Ok(await docker.OpenSessionAsync(datacenterId, vmId, DockerTargetKind.Container, request.Name, terminal: true,
            users.Current, ct)));

    /// <summary>
    ///     Abandons a logs or terminal session that was opened but never connected (window closed while opening): removed
    ///     right away, rather than at its expiry. Unknown, already connected or belonging to another person: nothing.
    /// </summary>
    /// <response code="200">Done (or nothing to do).</response>
    [HttpDelete("sessions/{sessionId}")]
    // Removes the person's pending session, in memory: neither Proxmox, nor the VM, nor the database changes. Closed to keys like
    // the opening of logs and terminal (a key never has a session to abandon).
    [ReadOnlyAction]
    [NotByToken(nameof(Messages.Error_ApiToken_NoShell))]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<bool>> AbandonSession(string datacenterId, int vmId, string sessionId)
    {
        docker.AbandonSession(datacenterId, vmId, sessionId, users.Current);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
