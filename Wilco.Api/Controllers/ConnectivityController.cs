using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Connection indicators in the header: state and ping of each infrastructure visible to the caller.</summary>
[ApiController]
[Route("api/connectivity")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
public sealed class ConnectivityController(IConnectivityService connectivity, IAccessContext access, ILaboService labo) : ControllerBase
{
    /// <summary>
    ///     State of each datacenter and PBS server, from the API's last check (configured interval, 30 s by default): reachable,
    ///     degraded, unreachable or unknown, ping (last and average), active URL, quorum, online nodes. Infrastructure reading on
    ///     "all" sees every datacenter; the others, only those in their scope (datacenter, pool or VM from the Permissions page,
    ///     lab datacenter), without the URLs; management, nothing. A right on a clients scope gives no indicator. PBS servers
    ///     require "See the PBS servers" (on "all").
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One entry per visible infrastructure.</response>
    [HttpGet]
    [AnyAuthenticated]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<InfraStatusDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<InfraStatusDto>>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<InfraStatusDto>>.Ok(await connectivity.GetAsync(await ViewerAsync(access, labo, ct), ct)));

    /// <summary>Connections the caller sees: the header indicators, and the "Nodes" family of the bell.</summary>
    internal static async Task<ConnectivityViewer> ViewerAsync(IAccessContext access, ILaboService labo, CancellationToken ct)
    {
        // "Infra read-only" limited to a datacenter (Permissions page) has the reading role: only a reading on all shows everything.
        var infrastructure = access.Scope(Capabilities.Infrastructure).IsEverything;
        var datacenters = new HashSet<string>(StringComparer.Ordinal);
        var laboOnly = new HashSet<string>(StringComparer.Ordinal);
        var partialOnly = new HashSet<string>(StringComparer.Ordinal);
        if (!infrastructure && access.Current is { } current)
        {
            foreach (var grant in current.Grants.Where(g => g is { ScopeType: ScopeType.Datacenter, ScopeId: not null }))
                datacenters.Add(grant.ScopeId!);
            // A right on a pool or a VM ("datacenter/pool", "datacenter/vmid") gives the indicator of its datacenter.
            foreach (var grant in current.Grants.Where(g => g is { ScopeType: ScopeType.Pool or ScopeType.Vm, ScopeId: not null }))
            {
                var datacenter = grant.ScopeId!.Split('/')[0];
                if (datacenters.Add(datacenter))
                    partialOnly.Add(datacenter);
            }

            // The lab datacenter as seen by a Lab account (its only rights): a green or red dot, without name, ping or nodes.
            if (ConnectivityRules.IsLaboAccount(current.Grants.Select(g => g.Capability)) && access.Allows(Capabilities.LaboUse, ScopeType.Labo) && (await labo.GetSettingsAsync(ct)).DatacenterId is { } laboDatacenter
                && datacenters.Add(laboDatacenter))
                laboOnly.Add(laboDatacenter);
        }

        return new ConnectivityViewer(infrastructure, datacenters, access.Scope(Capabilities.Pbs).IsEverything, laboOnly, partialOnly);
    }
}
