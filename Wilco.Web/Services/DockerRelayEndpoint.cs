using System.Globalization;
using System.Net.WebSockets;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     WebSocket relay of the live logs and the Docker terminal, and of the shell of a node, on the interface side: the browser
///     (xterm.js) connects to it with its session, the interface opens the API relay with the user's token (the API is not
///     exposed) and copies the stream, like the console.
/// </summary>
internal static class DockerRelayEndpoint
{
    public const string Path = "/docker/ws/{sessionId}";

    /// <summary>Shell of a node: same relay, to /api/node-shell/ws/{session}.</summary>
    public const string ShellPath = "/node-shell/ws/{sessionId}";

    public static void MapDockerRelay(this WebApplication app)
    {
        app.Map(Path, (HttpContext http, string sessionId, IApiTokenProvider tokens, IConfiguration configuration, ILoggerFactory loggers, OpenRelays relays) =>
            HandleAsync(http, $"docker/ws/{sessionId}", sessionId, tokens, configuration, loggers, relays)).RequireAuthorization(new AuthorizeAttribute { Roles = UserRoles.DockerSession });
        app.Map(ShellPath, (HttpContext http, string sessionId, IApiTokenProvider tokens, IConfiguration configuration, ILoggerFactory loggers, OpenRelays relays) =>
            HandleAsync(http, $"node-shell/ws/{sessionId}", sessionId, tokens, configuration, loggers, relays)).RequireAuthorization(new AuthorizeAttribute { Roles = UserRoles.NodeShell });
    }

    private static async Task HandleAsync(HttpContext http, string apiPath, string sessionId, IApiTokenProvider tokens, IConfiguration configuration,
        ILoggerFactory loggers, OpenRelays relays)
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

        var logger = loggers.CreateLogger(typeof(DockerRelayEndpoint));
        using var upstream = new ClientWebSocket();
        if (await tokens.GetTokenAsync() is { } token)
            upstream.Options.SetRequestHeader("Authorization", "Bearer " + token);
        if (http.Connection.RemoteIpAddress is { } ip)
            upstream.Options.SetRequestHeader("X-Forwarded-For", ip.ToString());
        // Person's language: the reason for the end of a session ("failed (code 1)") is written by the API, in this language.
        upstream.Options.SetRequestHeader("Accept-Language", CultureInfo.CurrentUICulture.Name);

        try
        {
            var apiBase = new Uri(ApiBase.Of(configuration) + "/");
            var uri = new Uri(apiBase, apiPath);
            await upstream.ConnectAsync(new UriBuilder(uri) { Scheme = uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri, http.RequestAborted);
        }
        catch (WebSocketException ex)
        {
            logger.LogWarning("Relais {Path} de l'API refusé ({Message})", apiPath.Split('/')[0], ex.Message);
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }

        using var downstream = await http.WebSockets.AcceptWebSocketAsync();
        // Also closed when the person signs out (other tab, detached window).
        using var relay = relays.Open(OpenRelays.SubjectOf(http.User));
        await WebSocketRelay.RunAsync(downstream, upstream, http.RequestAborted, relay.Stopped);
    }
}
