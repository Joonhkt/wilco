using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Clients space: home and pages of the clients visible to the caller, Guacamole connections, Uptime Kuma monitors, history,
///     operations on the VMs of a client's pool and arming of its datacenter. The scope (all, datacenter, client, VM) is checked by
///     the service on each call: an out-of-scope client answers 404, a VM of another client or a missing function 403 (recorded).
/// </summary>
[ApiController]
[Route("api/clients")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseClients)]
[Function(Capabilities.ClientsView)]
public sealed class ClientsController(IClientsService clients, IClientsSupportService support, ICurrentUserAccessor users, IAccessContext access,
    IClientEnvironmentService environments)
    : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>
    ///     Network block of the page: the VLANs of its zones read in Proxmox, the OpenTofu state read in Terrakube, the mismatches and
    ///     the origin of each machine; nothing is written. <c>Client</c> empty: its pool carries no client VLAN.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Environment of the client.</response>
    /// <response code="404">Unknown client, or outside the caller's scope.</response>
    [HttpGet("{code}/environment")]
    [ProducesResponseType(typeof(ApiResponse<ClientEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientEnvironmentDto>>> GetEnvironmentAsync(string code, CancellationToken ct)
    {
        // Like the page: VMs read, an out-of-scope client answers like a made-up code (no existence oracle); the environment shows
        // all the VMs and all the VLANs of the client: refused in a partial view.
        var client = await clients.FindSeenWholeAsync(code, Access, ct);
        return Ok(ApiResponse<ClientEnvironmentDto>.Ok(await environments.GetForClientAsync(client, ct)));
    }

    /// <summary>Home of the Clients space: the visible active clients, their VMs (running / total), alerts, last update, Uptime Kuma state.</summary>
    /// <response code="200">The home (the readings that failed are in <c>Notes</c>, without blocking the page).</response>
    [HttpGet("accueil")]
    [ProducesResponseType(typeof(ApiResponse<AccueilClientsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccueilClientsDto>>> GetAccueilAsync(CancellationToken ct) =>
        Ok(ApiResponse<AccueilClientsDto>.Ok(await clients.GetAccueilAsync(Access, ct)));

    /// <summary>
    ///     Alerts page of the Clients space: the alerts of the visible clients (stopped VMs, backups, verifications), the oldest
    ///     first, each with the tab of the page that talks about it.
    /// </summary>
    /// <param name="count">Menu badge: the count alone is enough (without reading who stopped each VM).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Alerts (the readings that failed are in <c>Notes</c>).</response>
    [HttpGet("alerts")]
    [ProducesResponseType(typeof(ApiResponse<ClientAlertsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientAlertsDto>>> GetAlertsAsync([FromQuery] bool count, CancellationToken ct) =>
        Ok(ApiResponse<ClientAlertsDto>.Ok(await clients.GetAlertsAsync(Access, !count, ct)));

    /// <summary>Support dashboard: operations started per day (14 days) and availability per day of the clients seen in full.</summary>
    /// <response code="200">Operations and availability (read from the database).</response>
    [HttpGet("support")]
    [ProducesResponseType(typeof(ApiResponse<ClientsSupportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientsSupportDto>>> GetSupportAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientsSupportDto>.Ok(await support.GetAsync(Access, ct)));

    /// <summary>Visible active clients (code, company name, datacenter), without their state: Ctrl+K palette.</summary>
    /// <response code="200">Clients, by company name.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientChoiceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientChoiceDto>>>> GetVisibleAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientChoiceDto>>.Ok(await clients.GetVisibleAsync(Access, ct)));

    /// <summary>Page of a client: header, VMs of the pool (state, node, RAM, CPU, uptime, IP, last backup), alerts, what the caller can do.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page.</response>
    /// <response code="404">Unknown client, or outside the caller's scope.</response>
    [HttpGet("{code}")]
    [ProducesResponseType(typeof(ApiResponse<ClientDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDetailDto>>> GetAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientDetailDto>.Ok(await clients.GetDetailAsync(code, Access, ct)));

    /// <summary>
    ///     Guacamole connections of the client, with the link that opens them in the browser (without a token: each person signs in with their
    ///     Guacamole account). Guacamole not set up or unreachable: the state says so, never an error.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Connections, or the state of the connector.</response>
    /// <response code="403">"VM access" function missing on this client.</response>
    [HttpGet("{code}/guacamole")]
    [Authorize(Roles = UserRoles.AccessClients)]
    [Function(Capabilities.ClientsAccess)]
    [ProducesResponseType(typeof(ApiResponse<ClientGuacamoleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientGuacamoleDto>>> GetGuacamoleAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientGuacamoleDto>.Ok(await clients.GetGuacamoleAsync(code, users.Current, Access, ct)));

    /// <summary>Uptime Kuma monitors of the client. Uptime Kuma not set up or unreachable: the state says so, never an error.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Monitors, or the state of the connector.</response>
    [HttpGet("{code}/monitors")]
    [ProducesResponseType(typeof(ApiResponse<ClientMonitorsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientMonitorsDto>>> GetMonitorsAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientMonitorsDto>.Ok(await clients.GetMonitorsAsync(code, Access, ct)));

    /// <summary>History of the client: audit log (page, operations, its VMs), Proxmox tasks of its VMs, Semaphore tasks of its environment.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">History, most recent first.</response>
    [HttpGet("{code}/history")]
    [ProducesResponseType(typeof(ApiResponse<ClientHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientHistoryDto>>> GetHistoryAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientHistoryDto>.Ok(await clients.GetHistoryAsync(code, Access, ct)));

    /// <summary>
    ///     Starts, restarts or cleanly stops a VM of the client's pool ("Operate the clients" on the client or on the VM). The datacenter
    ///     must be armed if it is in production (403 DATACENTER_LOCKED otherwise).
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="request">Action: Start, Reboot or Shutdown.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task started (followed in the task banner).</response>
    /// <response code="400">Action not offered from the client page.</response>
    /// <response code="403">VM of another client, missing function, or datacenter locked.</response>
    /// <response code="409">Action impossible in the current state of the VM.</response>
    [HttpPost("{code}/vms/{vmId:int}/power")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperateClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> PowerAsync(string code, int vmId, [FromBody] ClientPowerRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await clients.PowerAsync(code, vmId, request.Action, users.Current, Access, ct)));

    /// <summary>
    ///     Console of a running VM of the client's pool (Support): single-use session, to be connected by WebSocket to /api/console/{sessionId}
    ///     within 60 s. Exempt from arming (ArmingExemptions), signed on a production armed by passkey, recorded with the client (name and code in the detail), checked again on the client.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Session and VNC password.</response>
    /// <response code="403">VM of another client, or "VM access" function missing.</response>
    /// <response code="409">VM stopped.</response>
    [HttpPost("{code}/vms/{vmId:int}/console")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.AccessClients)]
    [Function(Capabilities.ClientsAccess)]
    [ProducesResponseType(typeof(ApiResponse<ConsoleTicketDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConsoleTicketDto>>> OpenConsoleAsync(string code, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<ConsoleTicketDto>.Ok(await clients.OpenConsoleAsync(code, vmId, users.Current, Access, ct)));

    /// <summary>Challenge to open the screen of a VM of the client on a production under "Production arming by passkey": the passkey signs this screen only; no data: nothing to sign.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="passkeys">Passkeys.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Challenge.</response>
    /// <response code="403">VM of another client, "VM access" function missing, or no active passkey.</response>
    [NotByToken]
    [HttpPost("{code}/vms/{vmId:int}/console/passkey/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.AccessClients)]
    [Function(Capabilities.ClientsAccess)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto?>>> ConsolePasskeyChallengeAsync(string code, int vmId, [FromServices] IPasskeyService passkeys,
        CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto?>.Ok(await passkeys.ConsoleChallengeAsync(users.Current, await clients.ConsoleGuestAsync(code, vmId, users.Current, Access, ct),
            [ConsoleMode.Vnc], ct)));

    /// <summary>Answer of the passkey: the signed screen opens for "Signed consoles and files: duration"; nothing is armed.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="request">Answer of the browser.</param>
    /// <param name="passkeys">Passkeys.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">End of the signature.</response>
    /// <response code="403">VM of another client, or "VM access" function missing.</response>
    [NotByToken]
    [HttpPost("{code}/vms/{vmId:int}/console/passkey")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.AccessClients)]
    [Function(Capabilities.ClientsAccess)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyOpeningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyOpeningDto>>> ConsolePasskeyAsync(string code, int vmId, [FromBody] PasskeyResponseRequest request,
        [FromServices] IPasskeyService passkeys, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyOpeningDto>.Ok(await passkeys.OpenAsync(users.Current, await clients.ConsoleGuestAsync(code, vmId, users.Current, Access, ct), false, request, ct)));

    /// <summary>Arming of the client's datacenter for the caller.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Arming state.</response>
    [HttpGet("{code}/arming")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> GetArmingAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await clients.GetArmingAsync(code, users.Current, Access, ct)));

    /// <summary>
    ///     4-digit code to copy to arm the client's datacenter ("Operate the clients", or "Update the clients" or "Destroy
    ///     a client" on the whole client).
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Code.</response>
    [NotByToken]
    [HttpPost("{code}/arming/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ArmingChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingChallengeDto>>> ArmingChallengeAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ArmingChallengeDto>.Ok(await clients.ArmingChallengeAsync(code, users.Current, Access, ct)));

    /// <summary>Arms the client's datacenter for the caller (audited), with the copied code.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Copied code (not needed on a test datacenter).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Arming state.</response>
    /// <response code="400">Missing, wrong or expired code.</response>
    [NotByToken]
    [HttpPost("{code}/arming")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> ArmAsync(string code, [FromBody] ArmRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await clients.ArmAsync(code, request, users.Current, Access, ct)));

    /// <summary>Disarms the client's datacenter for the caller, before the end of their arming (audited).</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Arming state.</response>
    [HttpDelete("{code}/arming")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> DisarmAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await clients.DisarmAsync(code, users.Current, Access, ct)));
}

/// <summary>
///     Client registry (infra Admin and Client operator: "Client registry" function, on all): pages, import from the pools
///     of a datacenter matched against the Semaphore environments, editing and deactivation. Nothing is written in Proxmox; in
///     Semaphore, only the client's environment (company name and version kept up to date, environment created for a page that has none).
/// </summary>
[ApiController]
[Route("api/clients-registry")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageClientsRegistry)]
[Function(Capabilities.ClientsRegistry, Check = FunctionCheck.Everything)]
public sealed class ClientsRegistryController(IClientRegistry registry, IClientChecksService checks, ICurrentUserAccessor users, IClientEnvironmentService environments)
    : ControllerBase
{
    /// <summary>
    ///     Detected clients: VLANs of the zones of the client datacenters, pool, machines, what is missing and what the OpenTofu
    ///     state (Terrakube) says about it; read-only.
    /// </summary>
    /// <response code="200">Detected clients (an unreadable datacenter is in <c>Notes</c>).</response>
    [HttpGet("detected")]
    [ProducesResponseType(typeof(ApiResponse<DetectedClientsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DetectedClientsDto>>> GetDetectedAsync(CancellationToken ct) =>
        Ok(ApiResponse<DetectedClientsDto>.Ok(await environments.DetectAsync(ct)));

    /// <summary>Takes over a detected client: its page is created from what was read, nothing is deployed or written elsewhere (recorded, refusals included).</summary>
    /// <param name="request">Datacenter and client number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page created.</response>
    /// <response code="400">Datacenter that does not host clients.</response>
    /// <response code="404">Client number not found in this datacenter.</response>
    /// <response code="409">Already in the registry, without a pool, or impossible code.</response>
    /// <response code="403">Datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost("detected/take-over")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDto>>> TakeOverAsync([FromBody] ClientTakeOverRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDto>.Ok(await environments.TakeOverAsync(request, users.Current, ct)));

    /// <summary>All pages, active first, with the version read by the checks (Version column, like the home).</summary>
    /// <response code="200">Pages.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientDto>>.Ok(await ReadAllAsync(registry, checks, ct)));

    /// <summary>Registry pages with the installed version read in the background: the same for the action and for the MCP tool that replays it.</summary>
    internal static async Task<IReadOnlyList<ClientDto>> ReadAllAsync(IClientRegistry registry, IClientChecksService checks, CancellationToken ct)
    {
        var read = checks.Summaries();
        return [.. (await registry.GetAllAsync(ct)).Select(c => c with { InstalledVersion = read.GetValueOrDefault(c.Code)?.InstalledVersion })];
    }

    /// <summary>Client datacenters offered (import, page), readable without "See the infrastructure".</summary>
    /// <response code="200">Datacenters.</response>
    [HttpGet("datacenters")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterRef>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterRef>>>> GetDatacentersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterRef>>.Ok(await registry.GetDatacentersAsync(ct)));

    /// <summary>Semaphore environments offered in a page (default project of the Integrations), or the state of the connector.</summary>
    /// <response code="200">Environments.</response>
    [HttpGet("semaphore-environments")]
    [ProducesResponseType(typeof(ApiResponse<ClientSemaphoreChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientSemaphoreChoicesDto>>> GetSemaphoreEnvironmentsAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientSemaphoreChoicesDto>.Ok(await registry.GetSemaphoreChoicesAsync(ct)));

    /// <summary>Preview of the import of a datacenter's pools: new, already known, without VMs (ignored), lab (excluded), invalid names.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    /// <response code="400">Datacenter that does not host clients ("Client datacenters" setting).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("import/{datacenterId}")]
    [ProducesResponseType(typeof(ApiResponse<ClientImportPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientImportPreviewDto>>> PreviewImportAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClientImportPreviewDto>.Ok(await registry.PreviewImportAsync(datacenterId, ct)));

    /// <summary>Imports the pools chosen among the new ones (all if the list is empty): one page per pool, to be completed afterwards.</summary>
    /// <param name="request">Datacenter and pools.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pages created and pools left out.</response>
    /// <response code="409">Simultaneous import.</response>
    [HttpPost("import")]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<ClientImportResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientImportResultDto>>> ImportAsync([FromBody] ClientImportRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientImportResultDto>.Ok(await registry.ImportAsync(request, users.Current, ct)));

    /// <summary>
    ///     Preview of the import from Semaphore: one line per environment of the default project (code, company name, pool, datacenter,
    ///     version), with its fate spelled out (new, already in the registry, invalid or reserved code, pool absent from the datacenter…).
    /// </summary>
    /// <response code="200">Preview (Semaphore not set up or unreadable: said in the preview, without lines).</response>
    [HttpGet("import-semaphore")]
    [ProducesResponseType(typeof(ApiResponse<ClientImportPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientImportPreviewDto>>> PreviewSemaphoreImportAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientImportPreviewDto>.Ok(await registry.PreviewSemaphoreImportAsync(ct)));

    /// <summary>
    ///     Imports the Semaphore environments chosen among the importable lines (all if the list is empty): one page per environment,
    ///     attached to it; pool absent from the datacenter: page created anyway, to be completed.
    /// </summary>
    /// <param name="request">Environments.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pages created and environments left out, with their reason.</response>
    /// <response code="409">Simultaneous import, or Semaphore not set up.</response>
    /// <response code="502">Semaphore unreadable.</response>
    [HttpPost("import-semaphore")]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<ClientImportResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientImportResultDto>>> ImportSemaphoreAsync([FromBody] ClientSemaphoreImportRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientImportResultDto>.Ok(await registry.ImportSemaphoreAsync(request, users.Current, ct)));

    /// <summary>
    ///     Deletes the page of a client never deployed (no machine in its pool, no deployment, no monitor); name typed again, datacenter armed.
    ///     A deployed or destroyed page remains for the history.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="confirm">Client name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page deleted.</response>
    /// <response code="400">Name not typed again.</response>
    /// <response code="404">Unknown page.</response>
    /// <response code="409">Client deployed, destroyed, task running, machine in the pool or monitors attached.</response>
    /// <response code="423">Client's datacenter not armed.</response>
    [HttpDelete("{code}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string>>> DeleteSheetAsync(string code, [FromQuery] string? confirm, CancellationToken ct)
    {
        await registry.DeleteSheetAsync(code, confirm, users.Current, ct);
        return Ok(ApiResponse<string>.Ok(code));
    }

    /// <summary>Creates a page by hand (pool checked on Proxmox).</summary>
    /// <param name="request">Page.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page created.</response>
    /// <response code="400">Invalid field, reserved code, datacenter that does not host clients, lab pool or pool absent from the datacenter.</response>
    /// <response code="409">Code already taken, or pool already attached to another client.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDto>>> CreateAsync([FromBody] ClientUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDto>.Ok(await registry.CreateAsync(request, users.Current, ct)));

    /// <summary>
    ///     Edits a page (the code never changes); <c>Active</c> deactivates or reactivates the client. A changed company name or
    ///     version goes into the client's Semaphore environment (<c>SemaphoreSync</c> says what was done; a Semaphore failure
    ///     does not prevent saving the page).
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Page.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page modified.</response>
    /// <response code="400">Invalid field, datacenter that does not host clients, lab pool or pool absent from the datacenter.</response>
    /// <response code="404">Unknown client.</response>
    /// <response code="409">Page modified in the meantime (the version read is outdated), or pool already attached to another client.</response>
    [HttpPut("{code}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDto>>> UpdateAsync(string code, [FromBody] ClientUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDto>.Ok(await registry.UpdateAsync(code, request, users.Current, ct)));

    /// <summary>Deactivates or reactivates a client without touching the rest of its page (nothing of a change made in the meantime is overwritten).</summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Active or not.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page.</response>
    /// <response code="404">Unknown client.</response>
    [HttpPut("{code}/active")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDto>>> SetActiveAsync(string code, [FromBody] ClientActiveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDto>.Ok(await registry.SetActiveAsync(code, request.Active, users.Current, ct)));

    /// <summary>
    ///     Semaphore environment of a page that has none (import not matched): the one already named after the client's code or pool
    ///     is attached without writing anything in it; otherwise it is created with the code, the company name, the pool, the version, the VMs of
    ///     the pool and the VLAN read on their first network card.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page, with what was done (<c>SemaphoreSync</c>).</response>
    /// <response code="404">Unknown client.</response>
    /// <response code="409">The page already has an environment, the client is destroyed, or Semaphore is not set up.</response>
    [HttpPost("{code}/semaphore-environment")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDto>>> CreateSemaphoreEnvironmentAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientDto>.Ok(await registry.CreateSemaphoreEnvironmentAsync(code, users.Current, ct)));
}
