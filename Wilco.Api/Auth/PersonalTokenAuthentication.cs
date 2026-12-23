using System.Text.Encodings.Web;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>
///     Personal API token ("Authorization: Bearer wlc_…"): the request acts under the identity of its owner, with their roles and
///     scopes (then computed as for any request, <see cref="WilcoClaimsTransformation" />). An unknown, expired or
///     revoked token answers 401, without falling back to another scheme.
/// </summary>
internal sealed class PersonalTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiTokenService tokens) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "PersonalToken";

    /// <summary>Default scheme of the API: the personal token if presented, otherwise the usual scheme (Entra ID, local accounts, Dev).</summary>
    public const string SelectorScheme = "Wilco";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (ApiTokenRules.FromAuthorizationHeader(Request.Headers.Authorization) is not { } token)
            return AuthenticateResult.NoResult();

        var result = await tokens.AuthenticateAsync(token, SchemeName, Context, Context.RequestAborted);
        return result.Principal is { } principal
            ? AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName))
            : AuthenticateResult.Fail(result.Failure ?? "clé refusée");
    }

    /// <summary>
    ///     Refusal of a missing, unknown, expired or revoked token: 401 with "WWW-Authenticate: Bearer" (expected by MCP clients)
    ///     and a readable message, instead of an empty body.
    /// </summary>
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        await Response.WriteAsJsonAsync(ApiResponse<object>.Fail(new ErrorDetail
        {
            Code = ApiErrorCodes.Unauthorized, Message = Messages.Error_ApiToken_Invalid
        }), Context.RequestAborted);
    }

    /// <summary>Is the request authenticated by a personal token?</summary>
    internal static bool IsTokenRequest(HttpContext context) => IsTokenPrincipal(context.User);

    /// <summary>
    ///     Does this principal come from a personal token? To be tested on the principal received during the rights transformation, where
    ///     <c>HttpContext.User</c> is not set yet.
    /// </summary>
    internal static bool IsTokenPrincipal(System.Security.Claims.ClaimsPrincipal principal) =>
        principal.Identity?.AuthenticationType == SchemeName;
}

internal static class PersonalTokenAuthenticationExtensions
{
    /// <summary>
    ///     Adds the personal token scheme and makes it the entry point: a "Bearer wlc_…" goes to the token, everything else to the scheme
    ///     <paramref name="fallbackScheme" /> (unchanged).
    /// </summary>
    public static IServiceCollection AddPersonalTokenAuthentication(this IServiceCollection services, string fallbackScheme)
    {
        services.AddSingleton<ApiTokenService>();
        services.AddSingleton<IApiTokenService>(sp => sp.GetRequiredService<ApiTokenService>());
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = PersonalTokenAuthenticationHandler.SelectorScheme;
                options.DefaultAuthenticateScheme = PersonalTokenAuthenticationHandler.SelectorScheme;
                options.DefaultChallengeScheme = PersonalTokenAuthenticationHandler.SelectorScheme;
                options.DefaultForbidScheme = PersonalTokenAuthenticationHandler.SelectorScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, PersonalTokenAuthenticationHandler>(PersonalTokenAuthenticationHandler.SchemeName, null)
            .AddPolicyScheme(PersonalTokenAuthenticationHandler.SelectorScheme, PersonalTokenAuthenticationHandler.SelectorScheme, options =>
                options.ForwardDefaultSelector = context =>
                    ApiTokenRules.FromAuthorizationHeader(context.Request.Headers.Authorization) is null
                        ? fallbackScheme
                        : PersonalTokenAuthenticationHandler.SchemeName);
        return services;
    }
}
