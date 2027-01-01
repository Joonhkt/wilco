using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.LinkedModules;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

// How a form has its server kept by a module: who may keep it, what the server shows, its key. The save and the removal are the present ones of each form.
// The right is the one that already opens the form, never the page of the modules; and never for an API key: a person compares a fingerprint, and approves
// a key.

/// <summary>Gives a server that wilco reaches itself to a place of its module. Never by an API key.</summary>
[ApiController]
[Route("api/modules/places")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[NotByToken]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class ModulePlaceLinksController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly PlaceLinks _Links = services.GetRequiredService<PlaceLinks>();

    /// <summary>
    ///     Links the server once its module has read it. The right to link a module, and that of the form of this very server, checked by the service.
    /// </summary>
    /// <response code="200">Linked.</response>
    /// <response code="400">Unknown kind, or place of another product.</response>
    /// <response code="403">Right missing, server not armed, or a signature to give first.</response>
    /// <response code="404">Unknown server or place.</response>
    /// <response code="409">Server or place not free, another server, one that a person must confirm, or work under way on it.</response>
    [HttpPost("link")]
    [ProducesResponseType(typeof(ApiResponse<ModulePlaceLinkedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModulePlaceLinkedDto>>> LinkAsync([FromBody] ModulePlaceLinkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ModulePlaceLinkedDto>.Ok(await _Links.LinkAsync(users.Current, request, ct)));
}

/// <summary>Module that keeps a Docker host, or may keep a new one.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/docker/place")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[NotByToken]
[Authorize(Roles = UserRoles.ConfigureVm)]
[Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
public sealed class DockerPlaceController(IDockerService docker, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Who keeps this host, or who may.</summary>
    /// <response code="200">Module of the host, or modules to choose from; neither: wilco reaches it itself.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<PlaceOfferDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceOfferDto>>> OfferAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<PlaceOfferDto>.Ok(await docker.PlaceOfferAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>The host key that the machine shows to the module, to compare it; nothing is retained.</summary>
    /// <response code="200">Host key.</response>
    /// <response code="400">Not an address of this VM, or no module keeps this host.</response>
    [HttpPost("probe")]
    [ProducesResponseType(typeof(ApiResponse<PlacePrintDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlacePrintDto>>> ProbeAsync(string datacenterId, int vmId, [FromBody] PlaceProbeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlacePrintDto>.Ok(await docker.ProbePlaceAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>The key with which the module opens the host: read, tried, renewed.</summary>
    /// <response code="200">Lines to paste on the host.</response>
    [HttpPost("key")]
    [ProducesResponseType(typeof(ApiResponse<PlaceKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceKeyDto>>> KeyAsync(string datacenterId, int vmId, [FromBody] PlaceKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlaceKeyDto>.Ok(await docker.PlaceKeyAsync(datacenterId, vmId, request.Step, users.Current, ct)));
}

/// <summary>Module that keeps a PBS server, or may keep a new one.</summary>
[ApiController]
[Route("api/pbs/place")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[NotByToken]
[Authorize(Roles = UserRoles.ReadPbs)]
[Authorize(Roles = UserRoles.ManageDatacenters)]
[Function(Capabilities.Datacenters)]
public sealed class PbsPlaceController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly ModuleServers _Servers = services.GetRequiredService<ModuleServers>();

    /// <summary>Who keeps this PBS, or who may keep a new one (no <paramref name="record" />).</summary>
    /// <response code="200">Module of the PBS, or modules to choose from; neither: wilco reaches it itself.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<PlaceOfferDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceOfferDto>>> OfferAsync([FromQuery] string? record, CancellationToken ct) =>
        Ok(ApiResponse<PlaceOfferDto>.Ok(await _Servers.OfferAsync(users.Current, ModuleServers.Pbs, record, ct)));

    /// <summary>The certificate that the PBS shows to the module, to compare it; nothing is retained.</summary>
    /// <response code="200">Certificate.</response>
    /// <response code="400">Address refused, or no module keeps this PBS.</response>
    [HttpPost("probe")]
    [ProducesResponseType(typeof(ApiResponse<PlacePrintDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlacePrintDto>>> ProbeAsync([FromBody] PlaceProbeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlacePrintDto>.Ok(await _Servers.ProbeAsync(users.Current, ModuleServers.Pbs, request, ct)));

    /// <summary>The key with which the module opens the PBS, if it has one: read, tried, renewed.</summary>
    /// <response code="200">Lines to paste on the PBS.</response>
    [HttpPost("key")]
    [ProducesResponseType(typeof(ApiResponse<PlaceKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceKeyDto>>> KeyAsync([FromBody] PlaceKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlaceKeyDto>.Ok(await _Servers.KeyAsync(users.Current, ModuleServers.Pbs, request.Record, request.Step, ct)));
}

/// <summary>Module that keeps an HAProxy, or may keep a new one.</summary>
[ApiController]
[Route("api/reverse-proxies/place")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[NotByToken]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class ReverseProxyPlaceController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly ModuleServers _Servers = services.GetRequiredService<ModuleServers>();

    /// <summary>Who keeps this HAProxy, or who may keep a new one (no <paramref name="record" />).</summary>
    /// <response code="200">Module of the HAProxy, or modules to choose from; neither: wilco reaches it itself.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<PlaceOfferDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceOfferDto>>> OfferAsync([FromQuery] string? record, CancellationToken ct) =>
        Ok(ApiResponse<PlaceOfferDto>.Ok(await _Servers.OfferAsync(users.Current, ModuleServers.HaProxy, record, ct)));

    /// <summary>The host key that the HAProxy shows to the module, to compare it; nothing is retained.</summary>
    /// <response code="200">Host key.</response>
    /// <response code="400">Address refused, or no module keeps this HAProxy.</response>
    [HttpPost("probe")]
    [ProducesResponseType(typeof(ApiResponse<PlacePrintDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlacePrintDto>>> ProbeAsync([FromBody] PlaceProbeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlacePrintDto>.Ok(await _Servers.ProbeAsync(users.Current, ModuleServers.HaProxy, request, ct)));

    /// <summary>The key with which the module opens the HAProxy: read, tried, renewed.</summary>
    /// <response code="200">Lines to paste on the HAProxy.</response>
    [HttpPost("key")]
    [ProducesResponseType(typeof(ApiResponse<PlaceKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PlaceKeyDto>>> KeyAsync([FromBody] PlaceKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PlaceKeyDto>.Ok(await _Servers.KeyAsync(users.Current, ModuleServers.HaProxy, request.Record, request.Step, ct)));
}
