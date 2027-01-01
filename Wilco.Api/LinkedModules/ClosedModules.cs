using Entities.Services;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;

namespace Wilco.Api.LinkedModules;

/// <summary>While the modules are closed (<see cref="WilcoOptions.ModulesOpen" />), their routes do not exist.</summary>
internal static class ClosedModules
{
    /// <summary>Before the authentication: nothing of the request is read, neither its body nor who sends it.</summary>
    public static void UseClosedModules(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IOptions<WilcoOptions>>().Value.ModulesOpen)
            return;
        app.MapWhen(context => context.Request.Path.StartsWithSegments(OpenModules.Routes, StringComparison.OrdinalIgnoreCase),
            closed => closed.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }));
    }
}
