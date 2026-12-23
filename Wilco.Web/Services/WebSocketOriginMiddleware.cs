using Entities.Services;

namespace Wilco.Services;

/// <summary>Refuses (403) a WebSocket opening request whose origin is not allowed (see <see cref="WebSocketOriginRules" />).</summary>
internal sealed class WebSocketOriginMiddleware(RequestDelegate next, WebConfigurationState state, IConfiguration configuration)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.WebSockets.IsWebSocketRequest
            && !WebSocketOriginRules.Allowed(context.Request.Headers.Origin.ToString(), state.Current.PublicUrl, state.Current.CertificateNames,
                [configuration.GetValue("Tls:PublicHttpsPort", TlsPlan.HttpsPort)], configuration["Security:WebSocketOrigins"]))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        return next(context);
    }
}
