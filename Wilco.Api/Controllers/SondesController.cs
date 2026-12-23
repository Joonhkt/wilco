using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>
///     Gatus probes: probes per client, alerts per client, wilco.yaml (to copy, or written on the configured Docker host), states read
///     from the Gatus API. Everything is audited; writing the file needs no arming (the target is visible).
/// </summary>
[ApiController]
[Route("api/probes")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Function(Capabilities.IntegrationsManage)]
public sealed class SondesController(ISondesService probes, IGatusClient gatus, ICurrentUserAccessor users, IClientRegistry clients, IAccessContext access)
    : ControllerBase
{
    /// <summary>Read the probes of a client and their state: "Set up integrations", or see the client (scope checked).</summary>
    private Task<bool> CanReadAsync(string? client, CancellationToken ct) =>
        CanReadAsync(UserRoles.AnyOf(User, UserRoles.ManageIntegrations), access.Current, client, clients, ct);

    /// <summary>
    ///     Read rule of the probes, shared with the MCP tool <c>list_probes</c>: "Set up integrations" sees everything; otherwise a client
    ///     code is mandatory and "See the clients" must cover that client.
    /// </summary>
    internal static async Task<bool> CanReadAsync(bool managesIntegrations, EffectiveAccessDto? current, string? client, IClientRegistry clients,
        CancellationToken ct)
    {
        if (managesIntegrations)
            return true;
        if (current is null)
            throw ApiException.Forbidden(Entities.Resources.Messages.Error_Access_Unavailable);
        return !string.IsNullOrWhiteSpace(client) && await clients.FindAsync(client, ct) is { } found
                                                  && ClientRules.CoversClient(current.Grants, Capabilities.ClientsView, found);
    }

    /// <summary>Probes, of one client if <paramref name="client" /> is given.</summary>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadProbes)]
    [Function(Capabilities.ClientsView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ProbeDto>>>> ListAsync([FromQuery] string? client, CancellationToken ct) =>
        await CanReadAsync(client, ct)
            ? Ok(ApiResponse<IReadOnlyList<ProbeDto>>.Ok(await probes.ListAsync(client, ct)))
            : throw ApiException.NotFound(F(Entities.Resources.Messages.Clients_Error_NotFound, client));

    /// <summary>Adds a probe (9971).</summary>
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [HttpPost]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<ProbeDto>>> AddAsync([FromBody] ProbeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ProbeDto>.Ok(await probes.AddAsync(request, users.Current, ct)));

    /// <summary>Edits a probe (9975).</summary>
    [HttpPut("{id:int}")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<ProbeDto>>> UpdateAsync(int id, [FromBody] ProbeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ProbeDto>.Ok(await probes.UpdateAsync(id, request, users.Current, ct)));

    /// <summary>Pauses a probe (9977) or resumes it (9978): "enabled: false" in wilco.yaml.</summary>
    [HttpPut("{id:int}/paused")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<ProbeDto>>> SetPausedAsync(int id, [FromQuery] bool paused, CancellationToken ct) =>
        Ok(ApiResponse<ProbeDto>.Ok(await probes.SetPausedAsync(id, paused, users.Current, ct)));

    /// <summary>Pauses (9977) or resumes (9978) all the probes of a VM.</summary>
    [HttpPut("vm/{datacenterId}/{vmId:int}/paused")]
    [Function(Capabilities.IntegrationsManage, Check = FunctionCheck.Everything)] // Gatus probes: a single configuration for all datacenters
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ProbeDto>>>> SetVmPausedAsync(string datacenterId, int vmId, [FromQuery] bool paused, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ProbeDto>>.Ok(await probes.SetVmPausedAsync(datacenterId, vmId, paused, users.Current, ct)));

    /// <summary>Removes a probe (9973).</summary>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(int id, CancellationToken ct)
    {
        await probes.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Alerts of each client.</summary>
    [HttpGet("alerts")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ProbeClientAlerts>>>> GetAlertsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ProbeClientAlerts>>.Ok(await probes.GetAlertsAsync(ct)));

    /// <summary>Sets up the alerts of a client (Teams, mail, webhook; secrets on the Gatus side).</summary>
    [HttpPut("alerts")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<ProbeClientAlerts>>> SetAlertsAsync([FromBody] ProbeClientAlerts alerts, CancellationToken ct) =>
        Ok(ApiResponse<ProbeClientAlerts>.Ok(await probes.SetAlertsAsync(alerts, users.Current, ct)));

    /// <summary>The generated wilco.yaml, to copy (nothing is written).</summary>
    [HttpGet("config")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    public async Task<ActionResult<ApiResponse<GatusConfigDto>>> GetConfigAsync(CancellationToken ct) =>
        Ok(ApiResponse<GatusConfigDto>.Ok(await probes.GetConfigAsync(ct)));

    /// <summary>Writes wilco.yaml on the Docker host configured in the Gatus integration (9553), without arming.</summary>
    /// <response code="409">No location configured: copy the YAML.</response>
    [HttpPost("config/write")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<GatusConfigDto>>> WriteConfigAsync(CancellationToken ct) =>
        Ok(ApiResponse<GatusConfigDto>.Ok(await probes.WriteConfigAsync(users.Current, ct)));

    /// <summary>Migration: the Uptime Kuma probes, ready or left out (nothing is changed).</summary>
    [HttpGet("migration")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    public async Task<ActionResult<ApiResponse<ProbeMigrationPreview>>> PreviewMigrationAsync(CancellationToken ct) =>
        Ok(ApiResponse<ProbeMigrationPreview>.Ok(await probes.PreviewMigrationAsync(ct)));

    /// <summary>Writes the chosen Uptime Kuma probes into Gatus (9976); Uptime Kuma is not changed.</summary>
    [HttpPost("migration")]
    [Authorize(Roles = UserRoles.ManageIntegrations)]
    [EnableRateLimiting("strict")]
    public async Task<ActionResult<ApiResponse<int>>> MigrateAsync([FromBody] ProbeMigrationRequest request, CancellationToken ct) =>
        Ok(ApiResponse<int>.Ok(await probes.MigrateAsync(request, users.Current, ct)));

    /// <summary>Probe states read from Gatus (availability over 30 days).</summary>
    /// <response code="409">Gatus is not configured.</response>
    /// <response code="502">Gatus unreachable.</response>
    [HttpGet("status")]
    [Authorize(Roles = UserRoles.ReadProbes)]
    [Function(Capabilities.ClientsView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GatusEndpointDto>>>> GetStatusAsync([FromQuery] string? client, CancellationToken ct)
    {
        if (!await CanReadAsync(client, ct))
            throw ApiException.NotFound(F(Entities.Resources.Messages.Clients_Error_NotFound, client));
        var all = await gatus.GetEndpointsAsync(ct);
        // With a given client, only its probes (Gatus group = client code): a Support never sees those of others.
        IReadOnlyList<GatusEndpointDto> shown = string.IsNullOrWhiteSpace(client)
            ? all
            : [.. all.Where(e => string.Equals(e.Group, client, StringComparison.OrdinalIgnoreCase))];
        return Ok(ApiResponse<IReadOnlyList<GatusEndpointDto>>.Ok(shown));
    }
}
