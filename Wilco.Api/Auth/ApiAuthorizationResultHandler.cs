using System.Diagnostics;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Wilco.Api.Middleware;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Auth;

/// <summary>
///     Authorization refusals (401 without a valid sign-in, 403 for a missing role of <c>[Authorize(Roles)]</c>) with an
///     <see cref="ApiResponse{T}" /> body that says what is missing (the functions that open the action), instead of an empty body. The scheme
///     answers first (code, WWW-Authenticate header); a scheme that has already written its body (personal token) keeps it. The audit of the
///     refusal remains that of the refusal middleware (<see cref="SecurityAuditMiddleware" />).
/// </summary>
internal sealed class ApiAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _Default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        await _Default.HandleAsync(next, context, policy, authorizeResult);
        if (authorizeResult.Succeeded || context.Response.HasStarted
                                      || context.Response.StatusCode is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden))
            return;

        var error = context.Response.StatusCode == StatusCodes.Status401Unauthorized
            ? new ErrorDetail { Code = ApiErrorCodes.Unauthorized, Message = MissingMessage(context) }
            : new ErrorDetail { Code = ApiErrorCodes.Forbidden, Message = Denied(authorizeResult.AuthorizationFailure, await KeyLacksAsync(context, authorizeResult.AuthorizationFailure)) };
        error = error with { TraceId = Activity.Current?.Id ?? context.TraceIdentifier };
        await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(error), context.RequestAborted);
    }

    /// <summary>
    ///     Refusal without a valid sign-in: an MCP client or a call with a token (wrong, revoked, of another format) is told about the token;
    ///     the interface, to reload the page.
    /// </summary>
    private static string MissingMessage(HttpContext context) =>
        context.Request.Path.StartsWithSegments(Mcp.LaboMcpExtensions.Path, StringComparison.OrdinalIgnoreCase) || ApiTokenRules.IsTokenAttempt(context.Request.Headers.Authorization)
            ? Messages.Error_ApiToken_Invalid
            : Messages.Error_Auth_Missing;

    /// <summary>
    ///     Call by a limited key, missing a role that the person holds: it is the key that lacks the right, not the person. The
    ///     roles of the person are read again without the limit of the key.
    /// </summary>
    private static async Task<bool> KeyLacksAsync(HttpContext context, AuthorizationFailure? failure)
    {
        if (WilcoClaimsTransformation.InputsOf(context) is not { Key: not null } inputs
            || failure?.FailedRequirements.OfType<RolesAuthorizationRequirement>().FirstOrDefault()?.AllowedRoles is not { } wanted
            || context.RequestServices.GetService<IAccessResolver>() is not { } resolver)
            return false;
        var held = await resolver.PersonRolesAsync(inputs, context.RequestAborted);
        return wanted.Any(role => held.Contains(role, StringComparer.Ordinal));
    }

    /// <summary>
    ///     Message for a missing role (pure core): the functions of the Permissions page that open the action ("Wilco.&lt;fonction&gt;"), otherwise a
    ///     general refusal (action reserved for a role that is not a function: infra Admin, interface).
    /// </summary>
    internal static string Denied(AuthorizationFailure? failure, bool keyLacksIt = false)
    {
        if (keyLacksIt)
            return Messages.Error_ApiToken_KeyLacksFunction;
        if (failure?.FailedRequirements.OfType<NotByTokenRequirement>().FirstOrDefault() is { } notByToken)
            return Messages.ResourceManager.GetString(notByToken.Message, Messages.Culture) ?? Messages.Error_ApiToken_NoHub;
        var roles = failure?.FailedRequirements.OfType<RolesAuthorizationRequirement>().FirstOrDefault()?.AllowedRoles ?? [];
        var functions = roles.Select(UserRoles.FunctionOf).OfType<string>()
            .Select(f => FunctionCatalog.Find(f)?.Label)
            .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return functions switch
        {
            [] => Messages.Roles_Error_RoleDenied,
            [var single] => F(Messages.Roles_Error_FunctionMissing, single),
            _ => F(Messages.Roles_Error_FunctionsMissing, ObjectList.Block(functions))
        };
    }
}
