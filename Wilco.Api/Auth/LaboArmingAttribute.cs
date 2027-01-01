using Microsoft.AspNetCore.Mvc.Filters;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>Actions of the lab: the arming taken from the lab covers what they write (<see cref="IArmingService.EnterLabo" />), and nothing else.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class LaboArmingAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        using var flow = context.HttpContext.RequestServices.GetRequiredService<IArmingService>().EnterLabo();
        await next();
    }
}
