using System.Security.Claims;
using Entities.Interfaces;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Wilco.Services;

/// <summary>
///     End of "view as" when the circuit closes (tab closed, page reloaded, session expired) without the admin having clicked
///     "Leave": the end is recorded in the audit log as on click, once the header is removed (the API accepts no write during
///     "view as"). Best effort: a failure (API unreachable, token refused) is logged, the closing continues.
/// </summary>
internal sealed class ViewAsCircuitHandler(ViewAsState viewAs, IProxmoxApiClient api, IHttpContextAccessor http, ILogger<ViewAsCircuitHandler> logger)
    : CircuitHandler
{
    /// <summary>Person signed in to the circuit, noted at each connection: the API token is derived from them.</summary>
    private ClaimsPrincipal? _User;

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (http.HttpContext?.User is { Identity.IsAuthenticated: true } user)
            _User = user;
        return Task.CompletedTask;
    }

    public override async Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (viewAs.End() is not { } target)
            return;

        // Circuit closed after losing its connection: no more HTTP context, from which the token providers get the person. The one of
        // the circuit's last connection, for this call only (the context only applies to the rest of this method).
        if (http.HttpContext is null && _User is not null)
            http.HttpContext = new DefaultHttpContext { User = _User };

        try
        {
            var response = await api.StopViewAsAsync(target, cancellationToken);
            if (!response.Success)
                logger.LogWarning("Fin de « voir comme » {Target} non tracée à la fermeture du circuit : {Error}", target, response.Error?.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Fin de « voir comme » {Target} non tracée à la fermeture du circuit", target);
        }
    }
}
