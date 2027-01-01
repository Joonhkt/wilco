using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Refuses (403) a WebSocket opening request that comes neither from the host the browser is on (<see cref="WebSocketOrigin" />) nor from an
///     address given in Settings (<see cref="WebSocketOriginRules" />).
/// </summary>
internal sealed class WebSocketOriginMiddleware(RequestDelegate next, WebConfigurationState state, IConfiguration configuration)
{
    public Task InvokeAsync(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (context.WebSockets.IsWebSocketRequest
            && !WebSocketOrigin.Allows(origin, context.Request.Host.Value)
            && !WebSocketOriginRules.Allowed(origin, state.Current.PublicUrl, state.Current.CertificateNames,
                [configuration.GetValue("Tls:PublicHttpsPort", TlsPlan.HttpsPort)], configuration["Security:WebSocketOrigins"]))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        return next(context);
    }
}
