using System.Net.WebSockets;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     WebSocket relay of the VNC console on the interface side: the browser (noVNC) connects to it with its session, the interface opens the
///     API relay with the user's token (the API is not exposed) and copies the stream.
/// </summary>
internal static class ConsoleRelayEndpoint
{
    public const string Path = "/console/ws/{sessionId}";

    /// <summary>Same rights as the API relay (<c>UserRoles.ConsoleRelay</c>): otherwise Support opens the window and the stream is refused.</summary>
    internal const string Roles = UserRoles.ConsoleRelay;

    public static void MapConsoleRelay(this WebApplication app) =>
        app.Map(Path, HandleAsync).RequireAuthorization(new AuthorizeAttribute { Roles = Roles });

    private static async Task HandleAsync(HttpContext http, string sessionId, IApiTokenProvider tokens, IConfiguration configuration, ILoggerFactory loggers,
        OpenRelays relays)
    {
        if (!http.WebSockets.IsWebSocketRequest || sessionId.Length != 32 || !sessionId.All(char.IsAsciiHexDigitLower))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Opened by a page of another site (with the person's cookie): refused.
        if (!WebSocketOrigin.Allows(http.Request.Headers.Origin.ToString(), http.Request.Host.Value))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var logger = loggers.CreateLogger(typeof(ConsoleRelayEndpoint));
        using var upstream = new ClientWebSocket();
        upstream.Options.AddSubProtocol("binary");
        if (await tokens.GetTokenAsync() is { } token)
            upstream.Options.SetRequestHeader("Authorization", "Bearer " + token);
        if (http.Connection.RemoteIpAddress is { } ip)
            upstream.Options.SetRequestHeader("X-Forwarded-For", ip.ToString());

        try
        {
            await upstream.ConnectAsync(ApiUri(configuration, sessionId), http.RequestAborted);
        }
        catch (WebSocketException ex)
        {
            // Unknown, expired or already used session (404), unreachable Proxmox (502): the browser sees a refused connection.
            logger.LogWarning("Console : relais de l'API refusé ({Message})", ex.Message);
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        var protocol = http.WebSockets.WebSocketRequestedProtocols.Contains("binary") ? "binary" : null;
        using var downstream = await http.WebSockets.AcceptWebSocketAsync(protocol);
        // Also closed when the person signs out (other tab, detached window).
        using var relay = relays.Open(OpenRelays.SubjectOf(http.User));
        await WebSocketRelay.RunAsync(downstream, upstream, http.RequestAborted, relay.Stopped);
    }

    /// <summary>ws://api:8080/api/console/{session} a partir de ApiBaseUrl (http → ws, https → wss).</summary>
    internal static Uri ApiUri(IConfiguration configuration, string sessionId)
    {
        var apiBase = new Uri(ApiBase.Of(configuration) + "/");
        var uri = new Uri(apiBase, $"console/{sessionId}");
        return new UriBuilder(uri) { Scheme = uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri;
    }
}
