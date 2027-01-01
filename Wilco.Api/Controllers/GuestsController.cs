using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>
///     VMs and containers of a datacenter. Each action checks its function on the VM (its datacenter, its pool, its VMID): a VM outside the
///     caller's scope answers 404, a missing function 403. Any change additionally requires an armed datacenter (production);
///     it is audited, and its Proxmox task followed in real time.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
public sealed class GuestsController(IGuestOperationsService guests, INewVmService newVms, IGuestLockWaiter locks, IInfraScope scope, ICurrentUserAccessor users,
    IAiExplainService ai, IAccessContext access, ISnapshotExpiryService expiries, IResourceScope resources)
    : ControllerBase
{
    /// <summary>
    ///     Change of a VM: started right away if the VM is free; busy, refused with "what it is running" unless the person
    ///     agreed to queue it (header <see cref="ApiHeaders.QueueIfBusy" />): waits until the VM is free (job, estimated
    ///     time), replayed with the account of the request.
    /// </summary>
    private async Task<ActionResult<ApiResponse<OperationResult>>> QueuedAsync(string datacenterId, int vmId, string auditAction,
        Func<AppUser, CancellationToken, Task<OperationResult>> operation, CancellationToken ct)
    {
        var user = users.Current;
        return Ok(ApiResponse<OperationResult>.Ok(await locks.RunAsync(datacenterId, vmId, user, auditAction, token => operation(user, token),
            ApiHeaders.QueueAccepted(Request.Headers.ContainsKey), ct)));
    }

    /// <summary>Additional function required on this VM by an option of the action: 403 with the scope's reason if it is missing.</summary>
    private async Task EnsureOnGuestAsync(string function, string datacenterId, int vmId, CancellationToken ct)
    {
        var (allowed, refused) = await scope.SplitAsync(function, [new GuestTarget { DatacenterId = datacenterId, VmId = vmId }], ct);
        if (allowed.Count == 0)
            throw ApiException.Forbidden(refused.Count > 0 && refused[0].Error is { } denied ? denied.Message : Entities.Resources.Messages.Error_Validation_Data);
    }

    /// <summary>
    ///     VM page: configuration, disks, network, possible actions, the caller's functions on it. IP addresses: those of the
    ///     configuration only (the QEMU agent, slower, is read by <see cref="GetAddressesAsync" />).
    /// </summary>
    /// <response code="200">Page.</response>
    /// <response code="404">Unknown VM (or outside the caller's scope).</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<GuestDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestDetailDto>>> GetAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var detail = await guests.GetDetailAsync(datacenterId, vmId, false, ct);
        return Ok(ApiResponse<GuestDetailDto>.Ok(detail with { Functions = scope.FunctionsOnGuest(datacenterId, vmId, detail.Summary.Pool) }));
    }

    /// <summary>
    ///     IP addresses of the VM read by the QEMU agent (interfaces of a container), with their interface; those of the configuration if they
    ///     are unreadable. Read separately from the page: a slow agent does not delay it.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Addresses (empty: none).</response>
    /// <response code="404">Unknown VM (or outside the caller's scope).</response>
    [HttpGet("addresses")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestIpAddress>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestIpAddress>>>> GetAddressesAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestIpAddress>>.Ok(await guests.GetKnownAddressesAsync(datacenterId, vmId, ct)));

    /// <summary>File systems seen by the guest agent: space actually used (empty without agent, stopped VM or LXC).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">File systems.</response>
    [HttpGet("filesystems")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestFileSystemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestFileSystemDto>>>> GetFileSystemsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestFileSystemDto>>.Ok(await guests.GetFileSystemsAsync(datacenterId, vmId, ct)));

    /// <summary>Metriques CPU / RAM / reseau (rrddata).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="timeframe">hour, day, week, month, year.</param>
    /// <param name="ct">Annulation.</param>
    /// <response code="200">Points.</response>
    [HttpGet("rrd")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RrdPoint>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RrdPoint>>>> GetRrdAsync(string datacenterId, int vmId,
        [FromQuery] string timeframe = "hour", CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<RrdPoint>>.Ok(await guests.GetRrdAsync(datacenterId, vmId, timeframe, ct)));

    /// <summary>
    ///     Instant counters of the VM (status/current): bytes per interface (net0…), operations and bytes per disk. The page derives
    ///     traffic and IOPS from them by difference between two readings; nothing is saved.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Counters.</response>
    [HttpGet("live")]
    [ProducesResponseType(typeof(ApiResponse<GuestLiveDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestLiveDto>>> GetLiveAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestLiveDto>.Ok(await guests.GetLiveAsync(datacenterId, vmId, ct)));

    /// <summary>Start, stop, restart, suspend, resume.</summary>
    /// <response code="200">Task started.</response>
    /// <response code="403">Function missing on this VM, or datacenter locked (DATACENTER_LOCKED).</response>
    /// <response code="409">Action impossible in the current state.</response>
    [HttpPost("power")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.PowerVm)]
    [Function(Capabilities.VmPower, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> PowerAsync(string datacenterId, int vmId, [FromBody] PowerRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.FromPower(request.Action), (user, token) => guests.PowerAsync(datacenterId, vmId, request.Action, ShutdownRules.Of(request.TimeoutSeconds, request.ForceStop), request.RetryOf, user, token), ct);

    /// <summary>
    ///     Opens a VNC console (or, with <c>?mode=Terminal</c>, the guest's terminal: termproxy): single-use session, to be connected by WebSocket on /api/console/{sessionId} within 60 s. Exempt
    ///     from arming (ArmingExemptions), signed on a production armed by passkey, audited. <c>aiConversation</c> (terminal ready): the person's conversation from which a
    ///     command will be typed without Enter, noted in the audit.
    /// </summary>
    /// <response code="200">Session and VNC password.</response>
    [HttpPost("console")]
    // The WebSocket relay refuses a personal token: the session does not open either.
    [NotByToken(nameof(Messages.Error_ApiToken_NoShell))]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConsoleVm)]
    [Function(Capabilities.VmConsole, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<ConsoleTicketDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConsoleTicketDto>>> OpenConsoleAsync(string datacenterId, int vmId, [FromQuery] ConsoleMode mode = ConsoleMode.Vnc,
        [FromQuery] long? aiConversation = null, CancellationToken ct = default)
    {
        // Another person's conversation: 404; another VM's: refusal.
        // Same VM number on another datacenter: that is not the conversation's VM (as for "Run").
        if (aiConversation is { } id && (await ai.TargetAsync(id, users.Current, ct) is not { } target || target.VmId != vmId
                                         || !string.Equals(target.DatacenterId, datacenterId, StringComparison.Ordinal)))
            throw ApiException.Validation(F(Messages.AiCommand_WrongTarget, vmId));
        return Ok(ApiResponse<ConsoleTicketDto>.Ok(await guests.OpenConsoleAsync(datacenterId, vmId, mode, users.Current, ct, aiConversation)));
    }

    /// <summary>
    ///     Challenge to open the screen or the terminal of a VM of a production under "Production arming by passkey": the passkey signs these only.
    ///     Without data: nothing to sign, they open.
    /// </summary>
    /// <response code="200">Challenge.</response>
    /// <response code="403">No active passkey for this person.</response>
    [NotByToken]
    [HttpPost("console/passkey/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConsoleVm)]
    [Function(Capabilities.VmConsole, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto?>>> ConsolePasskeyChallengeAsync(string datacenterId, int vmId,
        [FromBody] ConsolePasskeyRequest request, [FromServices] IPasskeyService passkeys, [FromServices] IInventoryService inventory, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto?>.Ok(await passkeys.ConsoleChallengeAsync(users.Current, await inventory.FindGuestAsync(datacenterId, vmId, ct),
            request.Modes, ct)));

    /// <summary>Answer of the passkey: the signed screen or terminal opens for "Signed consoles and files: duration"; nothing is armed.</summary>
    /// <response code="200">End of the signature.</response>
    [NotByToken]
    [HttpPost("console/passkey")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConsoleVm)]
    [Function(Capabilities.VmConsole, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyOpeningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyOpeningDto>>> ConsolePasskeyAsync(string datacenterId, int vmId, [FromBody] PasskeyResponseRequest request,
        [FromServices] IPasskeyService passkeys, [FromServices] IInventoryService inventory, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyOpeningDto>.Ok(await passkeys.OpenAsync(users.Current, await inventory.FindGuestAsync(datacenterId, vmId, ct), false, request, ct)));

    /// <summary>Enables / disables automatic start.</summary>
    /// <response code="200">Changed.</response>
    [HttpPut("onboot")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetOnbootAsync(string datacenterId, int vmId, [FromBody] OnbootRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SetOnboot, (user, token) => guests.SetOnbootAsync(datacenterId, vmId, request.Enabled, user, token), ct);

    /// <summary>Start order of the VM and that of the other VMs on its node.</summary>
    /// <response code="200">Start order.</response>
    [HttpGet("startup")]
    [ProducesResponseType(typeof(ApiResponse<GuestStartupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestStartupDto>>> GetStartupAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestStartupDto>.Ok(await guests.GetStartupAsync(datacenterId, vmId, ct)));

    /// <summary>Writes the start order (order, pause at start, shutdown timeout); all empty: the Proxmox values.</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Negative order, pause or timeout outside 0 to 3 600 s.</response>
    [HttpPut("startup")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetStartupAsync(string datacenterId, int vmId, [FromBody] GuestStartupRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SetStartup, (user, token) => guests.SetStartupAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Enables / disables the QEMU agent (taken into account at the VM's next start).</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Container (no QEMU agent).</response>
    [HttpPut("agent")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetAgentAsync(string datacenterId, int vmId, [FromBody] GuestAgentRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SetAgent, (user, token) => guests.SetAgentAsync(datacenterId, vmId, request.Enabled, user, token), ct);

    /// <summary>CPU type of the VM and the best one common to the datacenter's hosts, if it is better.</summary>
    /// <response code="200">CPU type.</response>
    /// <response code="400">Container (no CPU type).</response>
    [HttpGet("cpu-type")]
    [ProducesResponseType(typeof(ApiResponse<GuestCpuTypeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestCpuTypeDto>>> GetCpuTypeAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestCpuTypeDto>.Ok(await guests.GetCpuTypeAsync(datacenterId, vmId, ct)));

    /// <summary>Dynamic RAM (balloon) of the VM: state, current and proposed minimum, estimated reclaimable RAM.</summary>
    /// <response code="200">Balloon state.</response>
    /// <response code="400">Container (no balloon).</response>
    [HttpGet("balloon")]
    [ProducesResponseType(typeof(ApiResponse<GuestBalloonDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestBalloonDto>>> GetBalloonAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestBalloonDto>.Ok(await guests.GetBalloonAsync(datacenterId, vmId, ct)));

    /// <summary>Sets the balloon's minimum memory, without reboot; RAM is only given back if the host goes above ~80 %.</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Container, minimum out of bounds, or nothing to change.</response>
    [HttpPut("balloon")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetBalloonAsync(string datacenterId, int vmId, [FromBody] GuestBalloonRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SetBalloon, (user, token) => guests.SetBalloonAsync(datacenterId, vmId, request.MinimumMb, user, token), ct);

    /// <summary>Forces the balloon right away to the target (QEMU monitor); requires the Proxmox monitor privilege on the token.</summary>
    /// <response code="200">Command sent.</response>
    /// <response code="400">VM stopped, driver absent or target out of bounds.</response>
    /// <response code="403">The token does not have the monitor privilege.</response>
    [HttpPost("balloon/now")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> BalloonNowAsync(string datacenterId, int vmId, [FromBody] GuestBalloonNowRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.BalloonNow, (user, token) => guests.BalloonNowAsync(datacenterId, vmId, request.TargetMb, user, token), ct);

    /// <summary>Changes the CPU type (one of those that work on all hosts, or "host"); applied at the next cold start.</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Container, type that does not work on all hosts, or nothing to change.</response>
    [HttpPut("cpu-type")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetCpuTypeAsync(string datacenterId, int vmId, [FromBody] GuestCpuTypeRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SetCpuType, (user, token) => guests.SetCpuTypeAsync(datacenterId, vmId, request.CpuType, user, token), ct);

    /// <summary>I/O limits of each disk of the VM and the one proposed at a share of the hour's average throughput (Health); empty for a container.</summary>
    /// <response code="200">Disks and limits.</response>
    [HttpGet("io-limits")]
    [ProducesResponseType(typeof(ApiResponse<GuestIoLimitsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestIoLimitsDto>>> GetIoLimitsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestIoLimitsDto>.Ok(await guests.GetIoLimitsAsync(datacenterId, vmId, ct)));

    /// <summary>Sets or removes the I/O limits of the VM's disks, live, in one write (an empty field removes the limit); audited (n° 84).</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Container, unknown disk, limit out of bounds or nothing to change.</response>
    [HttpPut("io-limits")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetIoLimitsAsync(string datacenterId, int vmId, [FromBody] GuestIoLimitsRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.GuestIoLimit, (user, token) => guests.SetIoLimitsAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>
    ///     Network card targeted by "Plug back in" / "Unplug": its state, its declared fixed addresses and, when unplugged, the running
    ///     machines that already declare one of them (named only if the caller sees them, otherwise counted).
    /// </summary>
    /// <response code="200">Card.</response>
    /// <response code="400">Card unknown on this machine.</response>
    [HttpGet("nics/{key}/link")]
    [ProducesResponseType(typeof(ApiResponse<GuestNicLinkDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestNicLinkDto>>> GetNicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct)
    {
        var link = await guests.GetNicLinkAsync(datacenterId, vmId, key, ct);
        var seen = link.Conflicts.Where(c => scope.FunctionsOnGuest(datacenterId, c.VmId, c.Pool).Contains(Capabilities.Infrastructure)).ToList();
        return Ok(ApiResponse<GuestNicLinkDto>.Ok(link with
        {
            Conflicts = [.. seen.Select(c => c with { Pool = null })], HiddenConflicts = link.Conflicts.Count - seen.Count
        }));
    }

    /// <summary>
    ///     Plugs a network card back in or unplugs it (<c>link_down</c> of its netN line, the rest of the line kept), live like
    ///     <c>qm set</c>; audited (n° 68).
    /// </summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Unknown card, or already in the wanted state.</response>
    [HttpPut("nics/{key}/link")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetNicLinkAsync(string datacenterId, int vmId, string key, [FromBody] GuestNicLinkRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.GuestNicLink,
            (user, token) => guests.SetNicLinkAsync(datacenterId, vmId, key, request.Connected, user, token), ct);

    /// <summary>
    ///     "Keep current": cancels the pending config change of this key (revert), the current value remains after reboot.
    /// </summary>
    /// <response code="200">Change cancelled.</response>
    /// <response code="400">Invalid key, or nothing pending for it.</response>
    [HttpPost("pending/revert")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RevertPendingConfigAsync(string datacenterId, int vmId, [FromBody] PendingRevertRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.PendingRevert,
            (user, token) => guests.RevertPendingConfigAsync(datacenterId, vmId, request.Key, user, token), ct);

    /// <summary>Writes the VM's note (Proxmox description); empty: removes it.</summary>
    /// <response code="200">Saved.</response>
    /// <response code="400">Note too long.</response>
    [HttpPut("notes")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetNotesAsync(string datacenterId, int vmId, [FromBody] GuestNotesRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.GuestNotes, (user, token) => guests.SetNotesAsync(datacenterId, vmId, request.Notes, user, token), ct);

    /// <summary>Replaces the VM's tags (Proxmox configuration); empty: all removed.</summary>
    /// <response code="200">Saved.</response>
    /// <response code="400">Invalid tag, duplicate or too many tags.</response>
    [HttpPut("tags")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetTagsAsync(string datacenterId, int vmId, [FromBody] GuestTagsRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.GuestTags, (user, token) => guests.SetTagsAsync(datacenterId, vmId, request.Tags, user, token), ct);

    /// <summary>
    ///     Changes the VM's pool (removed from the old one, added to the new one); empty: removed from its pool. The new pool must be in the
    ///     person's scope: someone limited to pools can only put the VM into one of theirs.
    /// </summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Invalid pool.</response>
    /// <response code="403">Pool outside the scope.</response>
    [HttpPut("pool")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetPoolAsync(string datacenterId, int vmId, [FromBody] GuestPoolRequest request,
        CancellationToken ct)
    {
        var pool = (request.Pool ?? "").Trim();
        // Empty: the VM would leave every pool, hence the scope of a person limited to pools: reserved to the whole datacenter.
        // A pool: the right must be on that pool itself (or the datacenter), never only on the VM.
        var configure = access.Scope(Capabilities.VmConfig);
        if (!scope.FunctionsOnGuest(datacenterId, vmId, pool.Length > 0 ? pool : null).Contains(Capabilities.VmConfig, StringComparer.Ordinal)
            || (pool.Length == 0 ? !configure.CoversDatacenter(datacenterId) : !configure.CoversPool(datacenterId, pool)))
            throw ApiException.Forbidden(Messages.Error_Pool_Scope);
        return await QueuedAsync(datacenterId, vmId, AuditActions.GuestPool, (user, token) => guests.SetPoolAsync(datacenterId, vmId, pool, user, token), ct);
    }

    /// <summary>Pools (with their client) and tags of the person's scope, for the "Tags and pool" window of the page.</summary>
    /// <response code="200">Choices.</response>
    [HttpGet("pool-tags-options")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<GuestPoolTagsOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestPoolTagsOptionsDto>>> GetPoolTagsOptionsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vmId);
        return Ok(ApiResponse<GuestPoolTagsOptionsDto>.Ok(await newVms.GetPoolTagsOptionsAsync(datacenterId, Capabilities.VmConfig, ct)));
    }

    /// <summary>Sets or removes the Proxmox protection of the VM (no deletion, no restore over it).</summary>
    /// <response code="200">Done.</response>
    [HttpPut("protection")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetProtectionAsync(string datacenterId, int vmId, [FromBody] GuestProtectionRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.GuestProtection,
            (user, token) => guests.SetProtectionAsync(datacenterId, vmId, request.Protected, user, token), ct);

    /// <summary>Converts the stopped VM into a template (no way back: name or number typed again), like Proxmox's "Convert to template".</summary>
    /// <response code="200">Task started.</response>
    /// <response code="400">Name not typed again.</response>
    /// <response code="409">Container, running VM or already a template.</response>
    [HttpPost("template")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ConvertToTemplateAsync(string datacenterId, int vmId, [FromBody] TemplateConvertRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.TemplateConvert,
            (user, token) => guests.ConvertGuestToTemplateAsync(datacenterId, vmId, request.ConfirmName, user, token), ct);

    /// <summary>Changes the configured resources: sockets, cores, RAM, bridge / VLAN of the cards, disk enlargement.</summary>
    /// <response code="200">Changed (UPID of the last disk enlargement, if any).</response>
    /// <response code="400">Value out of bounds, unknown card or disk, or nothing to change.</response>
    [HttpPut("config")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateConfigAsync(string datacenterId, int vmId,
        [FromBody] GuestConfigUpdateRequest request, CancellationToken ct)
    {
        // Requested bridge and VLAN: within the caller's network scope (as for adding and changing a card).
        foreach (var network in request.Networks)
            await resources.EnsureNetworkAsync(Capabilities.VmConfig, datacenterId, network.Bridge, network.VlanTag, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.UpdateConfig, (user, token) => guests.UpdateConfigAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>ISOs the VM's node sees, for its CD drive (VirtIO drivers first for Windows).</summary>
    /// <response code="200">ISOs.</response>
    [HttpGet("isos")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<IsoFileDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<IsoFileDto>>>> GetIsoChoicesAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<IsoFileDto>>.Ok(ResourceScopeRules.Isos(await guests.GetIsoChoicesAsync(datacenterId, vmId, ct),
            resources.Of(Capabilities.VmConfig), datacenterId, i => i.VolId)));

    /// <summary>Inserts an ISO into the CD drive (first empty drive, otherwise a SCSI drive added live), or ejects the CDs (<c>iso</c> null).</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Invalid ISO or not visible from the node, container, nothing to eject.</response>
    [HttpPut("cdrom")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetCdromAsync(string datacenterId, int vmId, [FromBody] GuestCdromRequest request,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.Iso))
            await resources.EnsureIsoAsync(Capabilities.VmConfig, datacenterId, request.Iso, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.Cdrom, (user, token) => guests.SetCdromAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Adds a new disk (VM) on a storage of the node, at the first free drive of its bus.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Size, storage absent or too full, container.</response>
    [HttpPost("disks")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddDiskAsync(string datacenterId, int vmId, [FromBody] AddDiskRequest request,
        CancellationToken ct)
    {
        await resources.EnsureStorageAsync(Capabilities.VmConfig, datacenterId, request.Storage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.AddDisk, (user, token) => guests.AddDiskAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Removes a data disk (VM or container) in one action: detached then deleted. The disk name is typed again.</summary>
    /// <response code="200">Done.</response>
    /// <response code="404">Disk not found.</response>
    /// <response code="409">CD drive, cloud-init, EFI, TPM or system disk: not through this action.</response>
    [HttpPost("disks/remove")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveDiskAsync(string datacenterId, int vmId, [FromBody] RemoveDiskRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.RemoveDisk, (user, token) => guests.RemoveDiskAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Changes an existing disk (n° 93): cache, discard, SSD, IO thread, I/O mode, backup; the rest of its line is kept.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Request refused by validation.</response>
    /// <response code="404">Disk or volume absent from the machine.</response>
    [HttpPost("disks/edit")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateDiskAsync(string datacenterId, int vmId, [FromBody] UpdateDiskRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.EditDisk, (user, token) => guests.UpdateDiskAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Detaches a disk without destroying anything (n° 94): its volume stays, as unusedN.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Request refused by validation.</response>
    /// <response code="404">Disk or volume absent from the machine.</response>
    [HttpPost("disks/detach")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DetachDiskAsync(string datacenterId, int vmId, [FromBody] DetachDiskRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.DetachDisk, (user, token) => guests.DetachDiskAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Reattaches an unused volume (n° 95) on a bus and a slot.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Request refused by validation.</response>
    /// <response code="404">Disk or volume absent from the machine.</response>
    [HttpPost("disks/attach")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AttachDiskAsync(string datacenterId, int vmId, [FromBody] AttachDiskRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.AttachDisk, (user, token) => guests.AttachDiskAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Boot order of the VM (n° 96).</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Request refused by validation.</response>
    /// <response code="404">Disk or volume absent from the machine.</response>
    [HttpPost("boot-order")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetBootOrderAsync(string datacenterId, int vmId, [FromBody] BootOrderRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.BootOrder, (user, token) => guests.SetBootOrderAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Adds a cloud-init drive (n° 98).</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Request refused by validation.</response>
    /// <response code="404">Disk or volume absent from the machine.</response>
    [HttpPost("cloudinit-drive")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddCloudInitDriveAsync(string datacenterId, int vmId, [FromBody] AddCloudInitDriveRequest request, CancellationToken ct)
    {
        await resources.EnsureStorageAsync(Capabilities.VmConfig, datacenterId, request.Storage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.AddCloudInitDrive, (user, token) => guests.AddCloudInitDriveAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Changes an existing network card: network, VLAN, model, MAC, rate, MTU, firewall; the rest of the line is kept.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Key, network, VLAN, model, MAC, rate or MTU refused.</response>
    /// <response code="404">Card absent from the machine.</response>
    [HttpPut("network/{key}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateNetworkAsync(string datacenterId, int vmId, string key, [FromBody] UpdateNetworkRequest request,
        CancellationToken ct)
    {
        await resources.EnsureNetworkAsync(Capabilities.VmConfig, datacenterId, request.Bridge, request.VlanTag, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.NetworkEdit, (user, token) => guests.UpdateNetworkAsync(datacenterId, vmId, key, request, user, token), ct);
    }

    /// <summary>Removes a network card: the netN line deleted from the configuration.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM or container.</param>
    /// <param name="key">Card (net0…).</param>
    /// <param name="mac">MAC address of the card shown (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Done.</response>
    /// <response code="404">Card absent from the machine.</response>
    /// <response code="409">Another card than the one shown.</response>
    [HttpDelete("network/{key}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveNetworkAsync(string datacenterId, int vmId, string key, [FromQuery] string? mac, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.NetworkRemove, (user, token) => guests.RemoveNetworkAsync(datacenterId, vmId, key, user, token, mac), ct);

    /// <summary>Options of a container: swap, DNS, domain, IPv6 of net0, features, console; only what changes is written.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Value refused, or machine that is not a container.</response>
    [HttpPut("container/options")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateContainerOptionsAsync(string datacenterId, int vmId,
        [FromBody] UpdateContainerOptionsRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.ContainerOptions, (user, token) => guests.UpdateContainerOptionsAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Adds a new mount point: a volume of a storage of the node at the first free mpN; never a folder of the host.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Storage, size or path refused (system folder, path already mounted, bind).</response>
    [HttpPost("container/mounts")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddMountPointAsync(string datacenterId, int vmId, [FromBody] AddMountPointRequest request,
        CancellationToken ct)
    {
        // Storage of the volume: one of its object groups, as for a new disk.
        await resources.EnsureStorageAsync(Capabilities.VmConfig, datacenterId, request.Storage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.MountPointAdd, (user, token) => guests.AddMountPointAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>
    ///     Converts a privileged container into an unprivileged one, or the reverse (n° 46): backup, restore under a new number, verification,
    ///     name swap; the original stays, stopped. Name typed again.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Backup storage absent from the node.</response>
    /// <response code="409">Container protected, under HA, with snapshots, running without consent to stop it, or mounts that would not follow.</response>
    [HttpPost("container/convert")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.BackupVm)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ConvertContainerAsync(string datacenterId, int vmId, [FromBody] ConvertContainerRequest request,
        CancellationToken ct)
    {
        // Storage of the temporary backup: one of its object groups, as for a backup; the container stays on its storage.
        await resources.EnsureStorageAsync(Capabilities.VmBackups, datacenterId, request.BackupStorage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.ContainerConvert, (user, token) => guests.ConvertContainerAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Adds a new network card (VM or container) at the first free netN number, on a bridge or a VNet of the node.</summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Bridge or VNet absent from the node, VLAN on a VNet, unknown model.</response>
    /// <response code="409">No free card number left.</response>
    [HttpPost("network")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddNetworkAsync(string datacenterId, int vmId, [FromBody] AddNetworkRequest request,
        CancellationToken ct)
    {
        await resources.EnsureNetworkAsync(Capabilities.VmConfig, datacenterId, request.Bridge, request.VlanTag, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.AddNetwork, (user, token) => guests.AddNetworkAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Passes a PCI or USB device to the VM through a datacenter mapping: refused under HA; applied at the next start.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VM.</param>
    /// <param name="request">Type and mapping.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Device added.</response>
    /// <response code="409">VM under HA, mapping absent from the node, no free slot left.</response>
    [HttpPost("devices")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddDeviceAsync(string datacenterId, int vmId, [FromBody] GuestDeviceAddRequest request,
        CancellationToken ct)
    {
        // Mapping: the right on mappings on the VM's node, without the whole datacenter.
        await resources.EnsureMappingAsync(Capabilities.VmConfig, datacenterId, vmId, request.Mapping, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.GuestDeviceAdd, (user, token) => guests.AddDeviceAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>
    ///     Changes the password of an account of the VM through the QEMU agent (running VM); never queued after a task (the password
    ///     does not stay pending), never logged.
    /// </summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Account or password refused.</response>
    /// <response code="409">VM stopped, container or template.</response>
    [HttpPost("agent/password")]
    [EnableRateLimiting("strict")]
    // It opens the VM, as root perhaps: "VM command" function.
    [Authorize(Roles = UserRoles.GuestCommand)]
    [NeedsCommandsGrant]
    [Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetUserPasswordAsync(string datacenterId, int vmId, [FromBody] GuestPasswordRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.SetUserPasswordAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>Choices of the "Clone" window: proposed number (derived from the source's VNet), online nodes and their storages, cloud-init IP.</summary>
    /// <response code="200">Choices.</response>
    [HttpGet("clone-options")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<CloneOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloneOptionsDto>>> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<CloneOptionsDto>.Ok(await newVms.GetCloneOptionsAsync(datacenterId, vmId, ct)));

    /// <summary>Clones the VM (full, or linked from a template) to a node and a storage; cloud-init VM with fixed IP: a new IP (job).</summary>
    /// <response code="200">Task or job started.</response>
    /// <response code="400">Name, number, node, storage or IP refused.</response>
    /// <response code="409">Number or IP already taken.</response>
    [HttpPost("clone")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CloneAsync(string datacenterId, int vmId, [FromBody] CloneRequest request,
        CancellationToken ct)
    {
        // Scope of the clone (storage, node, pool, networks) checked again by NewVmService.CloneAsync, like the MCP.
        return await QueuedAsync(datacenterId, vmId, AuditActions.Clone, (user, token) => newVms.CloneAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>Snapshots of the VM.</summary>
    /// <response code="200">Snapshots, most recent first.</response>
    [HttpGet("snapshots")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SnapshotDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SnapshotDto>>>> GetSnapshotsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<SnapshotDto>>.Ok(SnapshotExpiryRules.WithDeleteAt(await guests.GetSnapshotsAsync(datacenterId, vmId, ct),
            await expiries.PlannedForGuestAsync(datacenterId, vmId, ct))));

    /// <summary>Creates a snapshot.</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("snapshots")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateSnapshotAsync(string datacenterId, int vmId,
        [FromBody] SnapshotCreateRequest request, CancellationToken ct)
    {
        // "Delete after" schedules a snapshot deletion: the right to delete a snapshot on the VM is also needed.
        if (request.AutoDelete != SnapshotAutoDelete.Manual)
            await EnsureOnGuestAsync(Capabilities.VmSnapshotsDelete, datacenterId, vmId, ct);

        return await QueuedAsync(datacenterId, vmId, AuditActions.SnapshotCreate, CreateAndPlanAsync(datacenterId, vmId, request), ct);
    }

    /// <summary>Creation of the snapshot, then ("Delete after") recording of its deletion, with the identity and groups of the request.</summary>
    private Func<AppUser, CancellationToken, Task<OperationResult>> CreateAndPlanAsync(string datacenterId, int vmId, SnapshotCreateRequest request)
    {
        var inputs = WilcoClaimsTransformation.InputsOf(HttpContext);
        return async (user, token) =>
        {
            var result = await guests.CreateSnapshotAsync(datacenterId, vmId, request, user, token);
            await expiries.PlanSnapshotAsync(datacenterId, vmId, request.Name, request.AutoDelete, request.AutoDeleteHours, user, inputs, token);
            // Creation started but failed afterwards: the scheduled deletion of a snapshot that does not exist is cancelled.
            if (request.AutoDelete != SnapshotAutoDelete.Manual && result.Upid is { } upid)
                expiries.CancelPlanIfCreationFails(datacenterId, vmId, request.Name, upid);
            return result;
        };
    }

    /// <summary>Rolls back to a snapshot (irreversible: typing the VM name required).</summary>
    /// <response code="200">Task started.</response>
    /// <response code="400">Confirmation missing or incorrect (CONFIRMATION_REQUIRED).</response>
    /// <response code="409">Another snapshot has this name since (<c>created</c>: when the one shown was taken).</response>
    [HttpPost("snapshots/{snapshot}/rollback")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RollbackSnapshotAsync(string datacenterId, int vmId, string snapshot,
        [FromBody] SnapshotRollbackRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SnapshotRollback, (user, token) => guests.RollbackSnapshotAsync(datacenterId, vmId, snapshot, request, user, token), ct);

    /// <summary>Deletes a snapshot (irreversible: typing the VM name required).</summary>
    /// <response code="200">Task started.</response>
    /// <response code="409">Another snapshot has this name since (<c>created</c>: when the one shown was taken).</response>
    [HttpDelete("snapshots/{snapshot}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DeleteSnapshotVm)]
    [Function(Capabilities.VmSnapshotsDelete, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteSnapshotAsync(string datacenterId, int vmId, string snapshot,
        [FromQuery] string confirmName, CancellationToken ct, [FromQuery] DateTimeOffset? created = null) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.SnapshotDelete,
            (user, token) => guests.DeleteSnapshotAsync(datacenterId, vmId, snapshot, confirmName, user, token, created), ct);

    /// <summary>Firewall of the VM (Firewall tab of the page): enabled or not, policies, rules.</summary>
    /// <response code="200">Firewall.</response>
    [HttpGet("firewall")]
    [ProducesResponseType(typeof(ApiResponse<GuestFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestFirewallDto>>> GetFirewallAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestFirewallDto>.Ok(await guests.GetFirewallAsync(datacenterId, vmId, ct)));

    /// <summary>Enables or disables the VM's firewall (arming, audit).</summary>
    /// <response code="200">Changed.</response>
    [HttpPut("firewall")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetFirewallAsync(string datacenterId, int vmId, [FromBody] GuestFirewallEnableRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Firewall, (user, token) => guests.SetFirewallAsync(datacenterId, vmId, request.Enabled, user, token), ct);

    /// <summary>Firewall options of the VM: enabled, policies, MAC and IP filters, log (arming, audit).</summary>
    /// <response code="200">Changed.</response>
    /// <response code="400">Invalid options.</response>
    [HttpPut("firewall/options")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetFirewallOptionsAsync(string datacenterId, int vmId,
        [FromBody] GuestFirewallOptionsRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Firewall, (user, token) => guests.SetFirewallOptionsAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Last lines of the VM's firewall log (reading).</summary>
    /// <response code="200">Log.</response>
    [HttpGet("firewall/log")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallLogLineDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallLogLineDto>>>> GetFirewallLogAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallLogLineDto>>.Ok(await guests.GetFirewallLogAsync(datacenterId, vmId, ct)));

    /// <summary>Adds a rule at the top of the VM's firewall (validated, arming, audit).</summary>
    /// <response code="200">Rule added.</response>
    /// <response code="400">Invalid rule.</response>
    [HttpPost("firewall/rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddFirewallRuleAsync(string datacenterId, int vmId, [FromBody] FirewallRuleRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Firewall, (user, token) => guests.AddFirewallRuleAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Changes the rule at this position (validated, read version checked, arming, audit); allowed with the firewall disabled.</summary>
    /// <response code="200">Rule changed.</response>
    /// <response code="400">Invalid rule.</response>
    /// <response code="409">The list has changed since it was read.</response>
    [HttpPut("firewall/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateFirewallRuleAsync(string datacenterId, int vmId, int pos,
        [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Firewall,
            (user, token) => guests.UpdateFirewallRuleAsync(datacenterId, vmId, pos, request, user, token), ct);

    /// <summary>Deletes the rule at this position (read version checked, arming, audit); the others keep their order.</summary>
    /// <response code="200">Rule deleted.</response>
    /// <response code="409">The list has changed since it was read.</response>
    [HttpDelete("firewall/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteFirewallRuleAsync(string datacenterId, int vmId, int pos, [FromQuery] string? digest,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Firewall,
            (user, token) => guests.DeleteFirewallRuleAsync(datacenterId, vmId, pos, digest, user, token), ct);

    /// <summary>Backups of the VM and storages available to start one.</summary>
    /// <response code="200">Backups.</response>
    [HttpGet("backups")]
    [ProducesResponseType(typeof(ApiResponse<GuestBackupsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestBackupsDto>>> GetBackupsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestBackupsDto>.Ok(await guests.GetBackupsAsync(datacenterId, vmId, ct)));

    /// <summary>Starts a vzdump backup of the VM, exempt from arming (ArmingExemptions), audited.</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("backups")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.BackupVm)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> BackupAsync(string datacenterId, int vmId, [FromBody] BackupRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.Backup, (user, token) => guests.BackupAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>
    ///     Restores a backup onto the VM (overwritten: disks and configuration replaced). Stopped VM and name typed again required; original
    ///     storages, or one storage of the node for all the disks.
    /// </summary>
    /// <response code="200">Task started.</response>
    /// <response code="409">VM running.</response>
    [HttpPost("backups/restore")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.BackupVm)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RestoreAsync(string datacenterId, int vmId, [FromBody] RestoreRequest request,
        CancellationToken ct)
    {
        // Empty storage: the VM goes back to its own.
        if (!string.IsNullOrWhiteSpace(request.Storage))
            await resources.EnsureStorageAsync(Capabilities.VmBackups, datacenterId, request.Storage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.Restore, (user, token) => guests.RestoreAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>
    ///     Migration plan: targets, RAM after migration (reserve included), local disks and resources. It shows the nodes: allowed with
    ///     the "VM migration" function on the VM, or to whoever reads the whole datacenter (as for read-only).
    /// </summary>
    /// <response code="200">Plan.</response>
    [HttpGet("migration-plan")]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Guest, WholeDatacenterReaders = true)]
    [ProducesResponseType(typeof(ApiResponse<MigrationPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MigrationPlanDto>>> GetMigrationPlanAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<MigrationPlanDto>.Ok(ResourceScopeRules.MigrationPlan(await guests.GetMigrationPlanAsync(datacenterId, vmId, ct),
            resources.Of(Capabilities.VmMigrate), datacenterId, resources.Of(Capabilities.Infrastructure))));

    /// <summary>Migrates the VM (live if it is running). Refused if the target does not have the RAM, reserve included.</summary>
    /// <response code="200">Task started.</response>
    /// <response code="409">Target refused (detailed reasons).</response>
    [HttpPost("migrate")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> MigrateAsync(string datacenterId, int vmId, [FromBody] MigrateRequest request,
        CancellationToken ct)
    {
        // The RAM reserve cannot be chosen from the API: only the steps of a maintenance change it.
        request = request with { Reserve = MigrationStorageRules.UserReserve(request.OverrideReserve) };
        // Snapshots deleted before the migration: the right to delete a snapshot on the VM, in addition to the migration.
        if (request.DeleteSnapshots.Count > 0)
            await EnsureOnGuestAsync(Capabilities.VmSnapshotsDelete, datacenterId, vmId, ct);
        // Storage named for the local disks: one of its object groups; with no storage chosen, Proxmox keeps the same one (nothing to check).
        foreach (var storage in ResourceScopeRules.MigrationStorages(request))
            await resources.EnsureStorageAsync(Capabilities.VmMigrate, datacenterId, storage, ct);

        return await QueuedAsync(datacenterId, vmId, AuditActions.Migrate, (user, token) => guests.MigrateAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>
    ///     Migrates the VM then moves its chosen shared disks on the target (Proxmox only copies local disks): one job. Requires
    ///     migration and disk moves on the VM.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Disk moves not allowed on this VM.</response>
    [HttpPost("migrate-and-move-disks")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> MigrateAndMoveDisksAsync(string datacenterId, int vmId, [FromBody] MigrateRequest request,
        CancellationToken ct)
    {
        request = request with { Reserve = MigrationStorageRules.UserReserve(request.OverrideReserve) };
        await EnsureOnGuestAsync(Capabilities.VmDisks, datacenterId, vmId, ct);
        // Destination storages of the disks (moved after the migration, or copied with it): those of its object groups.
        foreach (var target in request.MovesAfter.Select(m => m.TargetStorage).Concat(request.StorageMap?.Values ?? []).Append(request.TargetStorage)
                     .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal))
            await resources.EnsureStorageAsync(Capabilities.VmDisks, datacenterId, target, ct);
        // Snapshots deleted before the migration: same right as on /migrate.
        if (request.DeleteSnapshots.Count > 0)
            await EnsureOnGuestAsync(Capabilities.VmSnapshotsDelete, datacenterId, vmId, ct);

        return Ok(ApiResponse<JobDto>.Ok(await guests.MigrateAndMoveDisksAsync(datacenterId, vmId, request, users.Current, ct)));
    }

    /// <summary>Function whose storage scope is used for the list (<c>use</c> of <c>disk-storages</c>).</summary>
    private static string DiskStorageUse(string? use) => use switch
    {
        "config" => Capabilities.VmConfig,
        "backups" => Capabilities.VmBackups,
        _ => Capabilities.VmDisks
    };

    /// <summary>
    ///     Storages of the node that can receive a disk of the VM: allowed with the function of <paramref name="use" /> on the VM (the same as
    ///     <see cref="DiskStorageUse" />), or to whoever reads the whole datacenter.
    /// </summary>
    /// <remarks>
    ///     Narrowed to the storages of their object groups: those that submitting would accept. <paramref name="use" />: "config" for a
    ///     new disk, a cloud-init drive or a mount point ("Configuration" function), "backups" for a restore
    ///     ("Backups"), otherwise a move ("Disk moves").
    /// </remarks>
    /// <response code="200">Storages, most free first.</response>
    [HttpGet("disk-storages")]
    [Function(Capabilities.VmDisks, Check = FunctionCheck.Guest, WholeDatacenterReaders = true, Query = "use",
        QueryFunctions = ["config=" + Capabilities.VmConfig, "backups=" + Capabilities.VmBackups])]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StorageSummary>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StorageSummary>>>> GetDiskStoragesAsync(string datacenterId, int vmId,
        [FromQuery] string? use, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<StorageSummary>>.Ok(ResourceScopeRules.Storages(await guests.GetDiskTargetStoragesAsync(datacenterId, vmId, ct),
            resources.Of(DiskStorageUse(use)), datacenterId, s => s.Storage)));

    /// <summary>Moves a disk to another storage (qm disk move / pct move-volume).</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("disks/move")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MoveDiskVm)]
    [Function(Capabilities.VmDisks, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> MoveDiskAsync(string datacenterId, int vmId, [FromBody] MoveDiskRequest request,
        CancellationToken ct)
    {
        await resources.EnsureStorageAsync(Capabilities.VmDisks, datacenterId, request.TargetStorage, ct);
        return await QueuedAsync(datacenterId, vmId, AuditActions.MoveDisk, (user, token) => guests.MoveDiskAsync(datacenterId, vmId, request, user, token), ct);
    }

    /// <summary>
    ///     Moves several disks (VM page, "Move disks…"): one job, one move per disk one after the other ("1 / n"
    ///     in the task banner); a running container is stopped then restarted if the request says so.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="409">Request refused (disk, storage, space, running container, busy VM).</response>
    [HttpPost("disks/move-many")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MoveDiskVm)]
    [Function(Capabilities.VmDisks, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> MoveDisksAsync(string datacenterId, int vmId, [FromBody] MoveDisksRequest request,
        CancellationToken ct)
    {
        // Snapshots deleted before the move: the right to delete a snapshot on the VM, in addition to the move (like /migrate).
        if (request.DeleteSnapshots)
            await EnsureOnGuestAsync(Capabilities.VmSnapshotsDelete, datacenterId, vmId, ct);
        foreach (var target in request.Moves.Select(m => m.TargetStorage).Distinct(StringComparer.Ordinal))
            await resources.EnsureStorageAsync(Capabilities.VmDisks, datacenterId, target, ct);

        return Ok(ApiResponse<JobDto>.Ok(await guests.MoveDisksAsync(datacenterId, vmId, request, users.Current, ct)));
    }

    /// <summary>Adds the VM to HA, or changes the requested state.</summary>
    /// <response code="200">Changed.</response>
    [HttpPut("ha")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetHaAsync(string datacenterId, int vmId, [FromBody] HaRequest request,
        CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.HaAdd, (user, token) => guests.SetHaAsync(datacenterId, vmId, request, user, token), ct);

    /// <summary>Removes the VM from HA.</summary>
    /// <response code="200">Removed.</response>
    [HttpDelete("ha")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveHaAsync(string datacenterId, int vmId, CancellationToken ct) =>
        await QueuedAsync(datacenterId, vmId, AuditActions.HaRemove, (user, token) => guests.RemoveHaAsync(datacenterId, vmId, user, token), ct);

    /// <summary>
    ///     Repairs an HA service in error without stopping the VM: resource removed then added back with the same options (code 1124).
    /// </summary>
    /// <response code="200">Repaired.</response>
    [HttpPost("ha/repair")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RepairHaAsync(string datacenterId, int vmId, [FromQuery] string? job,
        [FromServices] IJobRunner jobs, CancellationToken ct)
    {
        // From the step of a running job: under that job's arming if it concerns this VM and its person asks;
        // otherwise (VM page, Health, another person) nothing changes, the veto asks for arming.
        using var armed = job is null ? null : jobs.EnterStepArming(job, datacenterId, vmId, users.Current);
        return await QueuedAsync(datacenterId, vmId, AuditActions.HaUpdate, (user, token) => guests.RepairHaAsync(datacenterId, vmId, user, token), ct);
    }

    /// <summary>
    ///     VM lock read at the source (page banner): task holding it and estimated time, or lock left without a task and its
    ///     cause (original task, Proxmox error lines).
    /// </summary>
    /// <response code="200">Lock; null if the VM is free.</response>
    [HttpGet("lock")]
    [ProducesResponseType(typeof(ApiResponse<GuestLockDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestLockDto?>>> GetLockAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestLockDto?>.Ok((await guests.GetLockAsync(datacenterId, vmId, ct))?.ToDto()));

    /// <summary>
    ///     Unlocks a VM whose lock was left without a task (crashed backup or migration): qm or pct unlock through the maintenance
    ///     SSH key (the Proxmox API reserves it to root@pam), under arming, audited.
    /// </summary>
    /// <response code="200">Unlocked (or already free).</response>
    /// <response code="409">A task still holds the VM, or the SSH command failed.</response>
    [HttpPost("unlock")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UnlockAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await locks.UnlockAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>Proxmox tasks of the VM.</summary>
    /// <response code="200">Tasks, most recent first.</response>
    [HttpGet("tasks")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskDto>>>> GetTasksAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TaskDto>>.Ok(await scope.ScrubAsync(await guests.GetGuestTasksAsync(datacenterId, vmId, ct), ct)));

    /// <summary>
    ///     Networks offered to the VM's cards (Resources window): SDN VNets of the datacenter and bridges of its node. Allowed with the
    ///     "VM configuration" function on the VM, or to whoever reads the whole datacenter.
    /// </summary>
    /// <response code="200">VNets then bridges, each by name.</response>
    [HttpGet("network-choices")]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest, WholeDatacenterReaders = true)]
    [ProducesResponseType(typeof(ApiResponse<GuestNetworkChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestNetworkChoicesDto>>> GetNetworkChoicesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        // Narrowed to the networks of their object groups: those that submitting a card would accept.
        var all = await guests.GetNetworkChoicesAsync(datacenterId, vmId, ct);
        return Ok(ApiResponse<GuestNetworkChoicesDto>.Ok(all with { Choices = await resources.NetworksAsync(Capabilities.VmConfig, datacenterId, all.Choices, ct) }));
    }

    /// <summary>HA groups of the datacenter (the VM's HA window): allowed with the "High availability" function on the VM, or to whoever reads the whole datacenter.</summary>
    /// <response code="200">Groups, by name; empty without groups (PVE 9: affinity rules).</response>
    [HttpGet("ha-groups")]
    [Function(Capabilities.VmHa, Check = FunctionCheck.Guest, WholeDatacenterReaders = true)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HaGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HaGroupDto>>>> GetHaGroupsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HaGroupDto>>.Ok(await guests.GetHaGroupsAsync(datacenterId, vmId, ct)));
}
