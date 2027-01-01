using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     Proxmox datacenters: configuration, connection test, arming. Reading only shows the datacenters in the caller's scope
///     (a datacenter of which they only see a pool or some VMs appears, without its nodes or storages).
/// </summary>
[ApiController]
[Route("api/datacenters")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class DatacentersController(IDatacenterService datacenters, IInventoryService inventory, INetworkService network, ICurrentUserAccessor users)
    : ControllerBase
{
    /// <summary>List of the datacenters in the caller's scope (without secret), with their arming state.</summary>
    /// <response code="200">Datacenters.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok(await datacenters.GetAllAsync(users.Current, ct)));

    /// <summary>One datacenter.</summary>
    /// <response code="200">Datacenter.</response>
    /// <response code="404">Unknown datacenter (or outside the caller's scope).</response>
    [HttpGet("{id}")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterDto>.Ok(await datacenters.GetAsync(id, users.Current, ct)));

    /// <summary>View of a datacenter: totals, nodes, storages, HA (on a pool or some VMs: their totals only).</summary>
    /// <response code="200">Datacenter view (health in error if unreachable).</response>
    [HttpGet("{id}/overview")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<DatacenterOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterOverviewDto>>> GetOverviewAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterOverviewDto>.Ok(await inventory.GetOverviewAsync(id, users.Current, ct)));

    /// <summary>
    ///     IP addresses of the datacenter's visible VMs, taken from the last reading of the Network report (done in the background, no reading
    ///     to Proxmox): inventory search by address, start of an address or network.
    /// </summary>
    /// <response code="200">Addresses per VM (empty until the datacenter has been read).</response>
    [HttpGet("{id}/guest-ips")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestIpsDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestIpsDto>>>> GetGuestIpsAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestIpsDto>>.Ok(await network.GetGuestIpsAsync(id, ct)));

    /// <summary>
    ///     SDN VNets of the datacenter's visible VMs, taken from the last reading of the Network report (done in the background, no reading
    ///     to Proxmox): VNet filter of the inventory.
    /// </summary>
    /// <response code="200">VNets per VM (empty until the datacenter has been read).</response>
    [HttpGet("{id}/guest-vnets")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestVnetsDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestVnetsDto>>>> GetGuestVnetsAsync(string id, CancellationToken ct) =>
        Ok(new ApiResponse<IReadOnlyList<GuestVnetsDto>> { Success = true, Data = await network.GetGuestVnetsAsync(id, ct) });

    /// <summary>
    ///     VMs of the datacenter without QEMU agent (option disabled, or silent agent), taken from the last reading of the Network report (done
    ///     in the background, no reading to Proxmox): "Without QEMU agent" filter of the inventory.
    /// </summary>
    /// <response code="200">VMs without agent (empty until the datacenter has been read).</response>
    [HttpGet("{id}/guest-agents")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestAgentGapDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestAgentGapDto>>>> GetGuestAgentGapsAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestAgentGapDto>>.Ok(await network.GetGuestAgentGapsAsync(id, ct)));

    /// <summary>
    ///     "Guest agent" tool: QEMU VMs of the datacenter without a responding agent (option disabled, not responding, stopped), taken from the
    ///     Network report (read if it never was, read again with "refresh"): no more calls to Proxmox than those of this report.
    /// </summary>
    /// <response code="200">States per VM (empty if the datacenter is unreadable: the text says why).</response>
    [HttpGet("{id}/guest-agents/triage")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<GuestAgentTriageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestAgentTriageDto>>> GetGuestAgentTriageAsync(string id, [FromQuery] bool refresh = false, CancellationToken ct = default) =>
        Ok(ApiResponse<GuestAgentTriageDto>.Ok(await network.GetGuestAgentTriageAsync(id, refresh, ct)));

    /// <summary>Adds a datacenter. The connection is tested before saving.</summary>
    /// <response code="201">Datacenter created.</response>
    /// <response code="400">Validation or connection failed (technical details and fingerprint of the observed certificate).</response>
    /// <response code="409">Name already taken.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status201Created)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> CreateAsync([FromBody] DatacenterUpsertRequest request, CancellationToken ct)
    {
        var created = await datacenters.CreateAsync(request, users.Current, ct);
        return Created($"/api/datacenters/{created.Id}", ApiResponse<DatacenterDto>.Ok(created));
    }

    /// <summary>Changes a datacenter. Empty secret = kept; connection tested again if its parameters change.</summary>
    /// <response code="200">Datacenter changed.</response>
    [HttpPut("{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> UpdateAsync(string id, [FromBody] DatacenterUpsertRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<DatacenterDto>.Ok(await datacenters.UpdateAsync(id, request, users.Current, ct)));

    /// <summary>Datacenter color (scheduler, tabs), picked with a click on its indicator from the palette.</summary>
    /// <response code="200">Datacenter with its color.</response>
    /// <response code="400">Color outside the palette.</response>
    [HttpPut("{id}/color")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> SetColorAsync(string id, [FromBody] DatacenterColorRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterDto>.Ok(await datacenters.SetColorAsync(id, request.Color, users.Current, ct)));

    /// <summary>"Allow the automatic tasks" on a datacenter just added: until then, wilco does nothing there by itself. The accounts of the people first.</summary>
    /// <response code="200">Allowed (nothing left to allow: unchanged).</response>
    [NotByToken]
    [HttpPost("{id}/automatic-tasks")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> AllowAutomaticTasksAsync(string id, [FromServices] IProxmoxIdentityTrigger identities, CancellationToken ct)
    {
        var allowed = await datacenters.AllowAutomaticTasksAsync(id, users.Current, ct);
        identities.Trigger(users.Current.Email);
        return Ok(ApiResponse<DatacenterDto>.Ok(allowed));
    }

    /// <summary>Deletes a datacenter from the application (nothing is changed on the Proxmox side).</summary>
    /// <response code="200">Deleted.</response>
    [HttpDelete("{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await datacenters.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tests a configuration (saved or being entered) without saving it.</summary>
    /// <response code="200">Test result (success or detailed failure).</response>
    [HttpPost("test")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<ConnectionTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnectionTestResult>>> TestAsync([FromBody] ConnectionTestRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ConnectionTestResult>.Ok(await datacenters.TestConnectionAsync(request, users.Current, ct)));

    /// <summary>
    ///     "wilco creates the token" ("New datacenter" wizard): with a Proxmox account (root@pam) and its password, creates
    ///     the user, the role, the rights and the token for the commands, and returns its secret once. Password never saved,
    ///     logged or audited; refused towards an unverified certificate; no MCP tool (root password through an AI: no).
    /// </summary>
    /// <response code="200">Token created, one-time code requested, certificate to verify, token already present, user or role belonging to someone else
    /// (nothing written).</response>
    /// <response code="400">Input refused, or account, password or code refused by Proxmox.</response>
    [HttpPost("token-bootstrap")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<TokenBootstrapResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenBootstrapResult>>> BootstrapTokenAsync([FromBody] TokenBootstrapRequest request,
        [FromServices] IDatacenterTokenBootstrap bootstrap, CancellationToken ct) =>
        Ok(ApiResponse<TokenBootstrapResult>.Ok(await bootstrap.CreateAsync(request, users.Current, ct)));

    /// <summary>
    ///     "Check rights" of the token: what the application can do with its effective rights, the paths where a deeper ACL
    ///     replaces that of /, and the commands that fix it. Read-only (datacenter reader, without arming).
    /// </summary>
    /// <response code="200">Token rights (without secret).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("{id}/token-rights")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<PveTokenRightsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PveTokenRightsDto>>> GetTokenRightsAsync(string id, [FromServices] ITokenRightsService rights,
        CancellationToken ct) =>
        Ok(ApiResponse<PveTokenRightsDto>.Ok(await rights.CheckAsync(id, users.Current, ct)));

    /// <summary>
    ///     "Check rights" ticking them off one by one: starts the check (audit included, once) and immediately returns the
    ///     list of expected functions, "pending"; <c>token-rights/{runId}</c> returns them ticked as the readings progress.
    /// </summary>
    /// <response code="200">Check started.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpPost("{id}/token-rights")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<TokenRightsProgressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenRightsProgressDto>>> StartTokenRightsAsync(string id, [FromServices] ITokenRightsService rights,
        CancellationToken ct) =>
        Ok(ApiResponse<TokenRightsProgressDto>.Ok(await rights.StartAsync(id, users.Current, ct)));

    /// <summary>State of a rights check started by the user: functions ticked so far, report when it is finished.</summary>
    /// <response code="200">State of the check.</response>
    /// <response code="404">Unknown datacenter or check.</response>
    [HttpGet("{id}/token-rights/{runId}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<TokenRightsProgressDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<TokenRightsProgressDto>> GetTokenRightsProgress(string id, string runId, [FromServices] ITokenRightsService rights) =>
        Ok(ApiResponse<TokenRightsProgressDto>.Ok(rights.Progress(id, runId, users.Current)));

    /// <summary>
    ///     4-digit code to copy in order to arm a production datacenter (single use, short lifetime). Allowed to anyone who has a function that
    ///     changes Proxmox on this datacenter, one of its pools or one of its VMs. "with": the same code also arms these other datacenters,
    ///     comma-separated (Relocate: source and destination in one action; Logs: the read-only ones), if the person can arm each of them.
    /// </summary>
    /// <response code="200">Code.</response>
    [NotByToken]
    [HttpPost("{id}/arming/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<ArmingChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingChallengeDto>>> ArmingChallengeAsync(string id, [FromQuery(Name = "with")] string? with,
        CancellationToken ct) =>
        Ok(ApiResponse<ArmingChallengeDto>.Ok(string.IsNullOrWhiteSpace(with)
            ? await datacenters.ArmingChallengeAsync(id, users.Current, ct)
            : await datacenters.PairArmingChallengeAsync(id, with.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), users.Current, ct)));

    /// <summary>Arms a production datacenter for the caller, with the copied 4-digit code (limited duration).</summary>
    /// <response code="200">Arming state.</response>
    /// <response code="400">Code missing, wrong or expired.</response>
    [NotByToken]
    [HttpPost("{id}/arming")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> ArmAsync(string id, [FromBody] ArmRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await datacenters.ArmAsync(id, users.Current, request, ct)));

    /// <summary>Disarms a datacenter for the caller.</summary>
    /// <response code="200">Arming state.</response>
    [HttpDelete("{id}/arming")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> DisarmAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await datacenters.DisarmAsync(id, users.Current, ct)));
}
