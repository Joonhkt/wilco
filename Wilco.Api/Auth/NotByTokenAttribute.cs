using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Auth;

/// <summary>
///     Action reserved for a person signed in to the interface, refused (403) to a call by personal token: arming (the code to copy
///     prevents the mechanical gesture, a token would read it and send it back on its own); accounts, roles, assignments and temporary passwords
///     (an account created by a token would arm itself; "Close everything": no writes on accounts, roles and groups). The
///     refusal is audited by the refusal middleware.
/// </summary>
/// <param name="message">Key of the refusal in <see cref="Messages" /> (by default <see cref="Messages.Error_ApiToken_NoArming" />).</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class NotByTokenAttribute(string message = nameof(Messages.Error_ApiToken_NoArming)) : Attribute, IActionFilter
{
    /// <summary>Key of the refusal message.</summary>
    public string Message { get; } = message;

    /// <summary>
    ///     Set on a controller: only its writes (<see cref="ApiTokenScopeMap.IsWrite" />) are refused to the token, its reads remain
    ///     open to it.
    /// </summary>
    public bool WritesOnly { get; init; }

    /// <summary>Text of the refusal, in the language of the request: the same for the API and for the MCP tool that replays the action.</summary>
    internal string Refusal => Messages.ResourceManager.GetString(Message, Messages.Culture) ?? Messages.Error_ApiToken_NoArming;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (!PersonalTokenAuthenticationHandler.IsTokenRequest(context.HttpContext))
            return;
        if (WritesOnly && context.ActionDescriptor is ControllerActionDescriptor action && !ApiTokenScopeMap.IsWrite(action.MethodInfo))
            return;
        throw ApiException.Forbidden(Refusal);
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}

/// <summary>
///     Entry point reserved for a person signed in to the interface, outside controllers (real-time hub, WebSocket relay of the console, of the
///     Docker terminal and of the node shell): a personal token is refused (403, with <paramref name="message" />, audited by the refusal
///     middleware). A hub connection keeps its groups computed when it opened, with no expiry for a token: it would still receive the
///     tasks after its revocation; an open relay would likewise survive the token's revocation.
/// </summary>
/// <param name="message">Key of the refusal in <see cref="Messages" /> (by default <see cref="Messages.Error_ApiToken_NoHub" />).</param>
internal sealed class NotByTokenRequirement(string message = nameof(Messages.Error_ApiToken_NoHub))
    : AuthorizationHandler<NotByTokenRequirement>, IAuthorizationRequirement
{
    /// <summary>Key of the refusal message.</summary>
    public string Message { get; } = message;

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, NotByTokenRequirement requirement)
    {
        if (context.User.Identity is { IsAuthenticated: true, AuthenticationType: not PersonalTokenAuthenticationHandler.SchemeName })
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
