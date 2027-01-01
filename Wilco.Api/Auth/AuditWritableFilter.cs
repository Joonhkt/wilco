using System.Reflection;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>
///     Action that remains possible while the audit cannot be written: disarm, revoke, sign in or out. Everything else that writes is refused
///     by <see cref="AuditWritableFilter" />; the list is pinned by a test.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowedWithoutAuditAttribute : Attribute;

/// <summary>
///     Refuses every action that writes (<see cref="ApiTokenScopeMap.IsWrite" />) before it acts when the audit cannot be written: a new action
///     is covered without a line of its own. After the check of the function: whoever has no right keeps their usual refusal.
/// </summary>
internal sealed class AuditWritableFilter(IAuditService audit) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor action && Applies(action.MethodInfo))
            await audit.EnsureWritableAsync(context.HttpContext.RequestAborted);
        await next();
    }

    internal static bool Applies(MethodInfo action) =>
        ApiTokenScopeMap.IsWrite(action) && action.GetCustomAttribute<AllowedWithoutAuditAttribute>() is null;
}
