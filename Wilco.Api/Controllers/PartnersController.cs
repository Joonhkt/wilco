using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Partners and sorting of clients' machines, with "Client registry": wilco data only, without
///     arming or Proxmox writes, always audited. A client has at most one partner.
/// </summary>
[ApiController]
[Route("api/clients-registry")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageClientsRegistry)]
[Function(Capabilities.ClientsRegistry, Check = FunctionCheck.Everything)]
public sealed class PartnersController(IPartnersService partners, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Partners, with the codes of their clients.</summary>
    /// <response code="200">Partners, by name.</response>
    [HttpGet("partners")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PartnerDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PartnerDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<PartnerDto>>.Ok(await partners.GetAllAsync(ct)));

    /// <summary>Page of a partner: figures, its clients (servers, environments, health), its own servers.</summary>
    /// <response code="200">Page.</response>
    /// <response code="404">Unknown partner.</response>
    [HttpGet("partners/{code}")]
    [ProducesResponseType(typeof(ApiResponse<PartnerDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PartnerDetailDto>>> GetAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<PartnerDetailDto>.Ok(await partners.GetDetailAsync(code, ct)));

    /// <summary>Creates a partner (code in the format of a client code, taken neither by a client nor by a partner).</summary>
    /// <response code="200">Partner created.</response>
    /// <response code="400">Invalid field.</response>
    /// <response code="409">Code already taken.</response>
    [HttpPost("partners")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PartnerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PartnerDto>>> CreateAsync([FromBody] PartnerUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PartnerDto>.Ok(await partners.CreateAsync(request, users.Current, ct)));

    /// <summary>Changes a partner (name, datacenter and pool of its own servers); the code does not change.</summary>
    /// <response code="200">Partner changed.</response>
    /// <response code="400">Invalid field.</response>
    /// <response code="404">Unknown partner.</response>
    [HttpPut("partners/{code}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PartnerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PartnerDto>>> UpdateAsync(string code, [FromBody] PartnerUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PartnerDto>.Ok(await partners.UpdateAsync(code, request, users.Current, ct)));

    /// <summary>Attaches clients to the partner; a client with another partner is removed from it (only one at a time).</summary>
    /// <response code="200">Partner, with its clients.</response>
    /// <response code="400">Unknown client.</response>
    /// <response code="404">Unknown partner.</response>
    [HttpPost("partners/{code}/clients")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PartnerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PartnerDto>>> AttachAsync(string code, [FromBody] PartnerAttachRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PartnerDto>.Ok(await partners.AttachAsync(code, request, users.Current, ct)));

    /// <summary>Removes a client from the partner: its servers do not change, it stays in the registry.</summary>
    /// <response code="200">Partner, with its clients.</response>
    /// <response code="404">Unknown partner, or client that is not in it.</response>
    [HttpDelete("partners/{code}/clients/{client}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PartnerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PartnerDto>>> DetachAsync(string code, string client, CancellationToken ct) =>
        Ok(ApiResponse<PartnerDto>.Ok(await partners.DetachAsync(code, client, users.Current, ct)));

    /// <summary>Deletes a partner: only without any attached client or linked group, its name typed again (destructive action).</summary>
    /// <response code="200">Partner deleted.</response>
    /// <response code="400">Wrong name typed again.</response>
    /// <response code="404">Unknown partner.</response>
    /// <response code="409">Clients still attached (how many), or linked directory group.</response>
    [HttpDelete("partners/{code}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string code, [FromQuery] string? confirm, CancellationToken ct)
    {
        await partners.DeleteAsync(code, confirm, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>"Sort the machines" of a client: environment and role of each one (sorting in wilco only, nothing on Proxmox).</summary>
    /// <response code="200">Lines saved.</response>
    /// <response code="400">Machine outside the client's pool, unknown value, empty list.</response>
    /// <response code="404">Unknown client.</response>
    [HttpPut("{code}/servers")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ServerClassItem>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ServerClassItem>>>> SetServersAsync(string code, [FromBody] ServerClassesRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ServerClassItem>>.Ok(await partners.SetServerClassesAsync(code, request, users.Current, ct)));
}
