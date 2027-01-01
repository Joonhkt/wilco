using Entities.Models;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>
///     Right of an action that waits for its turn (VM busy): the request that asked for it was judged when it came, which may be long ago when the
///     turn comes. The VM may since have left what the person may act on, the person have lost the right, or the key been revoked.
/// </summary>
internal sealed class QueuedRight(IHttpContextAccessor http, IAccessResolver resolver, IAccessContext access, FunctionGuard guard)
{
    /// <summary>
    ///     To call when the turn comes: the function of the action of this request, judged again on the same object with the rights of that moment
    ///     (<see cref="Exceptions.ApiException" /> if they are gone). Null outside an API request, that nobody asked for.
    /// </summary>
    public Func<CancellationToken, Task>? Capture()
    {
        if (http.HttpContext is not { } context || WilcoClaimsTransformation.InputsOf(context) is not { } inputs
            || context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor>() is not { } action
            || FunctionFilter.Find(action) is not { Check: not FunctionCheck.Role } found)
            return null;
        // Read now: the request is over when the turn comes.
        var function = found.Query is { } query ? found.ForQuery(context.Request.Query[query].ToString()) : found;
        var route = context.Request.RouteValues.ToDictionary(v => v.Key, v => v.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
        var target = $"{context.Request.Method} {context.Request.Path}";
        return async ct =>
        {
            var now = await resolver.ResolveScheduledAsync(inputs, ct);
            using (access.As(now.Active ? now : new EffectiveAccessDto { PrincipalId = now.PrincipalId, DisplayName = now.DisplayName, Active = false }))
                await guard.CheckAsync(function, name => route[name], target, ct, audited: false);
        };
    }
}
