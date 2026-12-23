using System.Net;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Wilco.Components;
using Wilco.Services.Auth;
using Wilco.Shared.Components.Walls;

namespace Wilco.Services;

/// <summary>
///     TV of a display link: <c>/tv</c> (the page, without a token) and <c>/tv/view</c> (the rendered wall, token in the
///     <c>X-Wall-Token</c> header), anonymous. The interface relays to <c>GET api/wall-display</c> with its technical token; the API judges the token
///     and computes
///     the wall within the scope kept at creation. Nothing else is reachable without signing in.
/// </summary>
public static class PublicWallEndpoint
{
    public const string HttpClientName = "public-wall";

    public static void MapPublicWall(this WebApplication app)
    {
        app.MapGet(WallLinkRules.PublicPath, () => new RazorComponentResult<PublicWallPage>()).AllowAnonymous();
        app.MapGet(WallLinkRules.PublicPath + "/view", ViewAsync).AllowAnonymous();
    }

    private static async Task<IResult> ViewAsync(HttpContext http, IHttpClientFactory clients, IConfiguration configuration,
        Microsoft.Extensions.Options.IOptions<UiAuthenticationOptions> options, TimeProvider time)
    {
        http.Response.Headers.CacheControl = "no-store";
        // Refusal without a "This page does not exist" page on top: the TV only reads the code.
        if (http.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages)
            pages.Enabled = false;
        var token = http.Request.Headers[WallLinkRules.Header].ToString();
        if (!WallLinkRules.IsWellFormed(token))
            return Results.Unauthorized();

        using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase.Of(configuration) + "/wall-display");
        request.Headers.TryAddWithoutValidation(WallLinkRules.Header, token);
        // Technical token of the interface (Wilco.Web role): the only caller accepted by the API; the TV has neither account nor cookie.
        if (LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey) is { } key)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
                LocalApiTokens.ForWeb(key, time));
        if (http.Connection.RemoteIpAddress is { } ip)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", ip.ToString());

        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, http.RequestAborted);
        if (response.StatusCode is HttpStatusCode.Unauthorized)
            return Results.Unauthorized();
        if (!response.IsSuccessStatusCode)
            return Results.StatusCode(response.StatusCode is HttpStatusCode.TooManyRequests ? StatusCodes.Status429TooManyRequests : StatusCodes.Status502BadGateway);
        var view = (await response.Content.ReadFromJsonAsync<ApiResponse<WallViewDto>>(http.RequestAborted))?.Data;
        if (view is null)
            return Results.StatusCode(StatusCodes.Status502BadGateway);

        http.Response.Headers["X-Wall-Refresh"] = view.RefreshSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        http.Response.Headers["X-Wall-Page-Seconds"] = view.PageSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new RazorComponentResult<WallView>(new Dictionary<string, object?>
        {
            [nameof(WallView.View)] = view, [nameof(WallView.Title)] = view.Title, [nameof(WallView.ForceDark)] = view.ForceDark, [nameof(WallView.Public)] = true
        });
    }
}
