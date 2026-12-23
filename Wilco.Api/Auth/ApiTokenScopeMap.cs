using System.Reflection;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Wilco.Api.Services;

namespace Wilco.Api.Auth;

/// <summary>
///     Rights of an API token applied to the API: the table (domain, level) → functions, built once from the controller
///     actions (<see cref="ApiTokenScopes" /> for the domain, the HTTP method for the level, <see cref="FunctionAttribute" /> for the
///     function), and the check of an action.
/// </summary>
internal static class ApiTokenScopeMap
{
    private static readonly Lazy<IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>>> _Table = new(BuildTable);

    /// <summary>Functions by domain and by level.</summary>
    public static IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> Table => _Table.Value;

    /// <summary>API controllers.</summary>
    internal static IEnumerable<Type> Controllers =>
        typeof(ApiTokenScopeMap).Assembly.GetTypes().Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t));

    /// <summary>Actions of a controller (public methods with an HTTP verb).</summary>
    internal static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(true).Any());

    /// <summary>Does an action write? Everything except GET, HEAD and the actions marked as having no effect
    /// (<see cref="ReadOnlyActionAttribute" />).</summary>
    public static bool IsWrite(MethodInfo action) =>
        action.GetCustomAttribute<ReadOnlyActionAttribute>() is null
        && action.GetCustomAttributes<HttpMethodAttribute>(true).SelectMany(a => a.HttpMethods).Any(m => m is not ("GET" or "HEAD"));

    /// <summary>
    ///     Does the token open this action? A controller without a domain is refused. Free commands (<see cref="ApiTokenScopes.Commands" />):
    ///     refused without a token that carries this right, even for an old-style token (<paramref name="grants" /> null). Only applies to a request
    ///     made by a token: a browser session has no token, only its roles count (<see cref="ApiTokenScopeFilter" />).
    /// </summary>
    public static bool AllowsAction(IReadOnlyCollection<string>? grants, Type controller, MethodInfo action, string? tool) =>
        // Root inside the guest outside the "commands" domain: the right checked on purpose, in addition to that of the domain.
        (action.GetCustomAttribute<NeedsCommandsGrantAttribute>() is null || ApiTokenScopes.Allows(grants, ApiTokenScopes.Commands, ApiTokenLevel.Write))
        && (ApiTokenScopes.DomainOfController(controller.Name) is var domain && ApiTokenScopes.IsExplicit(domain)
            ? ApiTokenScopes.Allows(grants, domain!, ApiTokenLevel.Write)
            : grants is null
              || (domain is not null
                  && ApiTokenScopes.Allows(grants, domain, IsWrite(action) ? ApiTokenLevel.Write : ApiTokenLevel.Read, domain == ApiTokenScopes.Tools ? tool : null)));

    /// <summary>Rights of the request's token: null if it is not made by a restricted token.</summary>
    public static IReadOnlyList<string>? Grants(HttpContext? context) =>
        context is not null && PersonalTokenAuthenticationHandler.IsTokenRequest(context)
            ? ApiTokenScopes.Parse(context.User.FindFirst(ApiTokenService.ScopeClaim)?.Value)
            : null;

    /// <summary>Functions opened by the token (null: old-style token, all of them).</summary>
    public static IReadOnlySet<string>? AllowedFunctions(IReadOnlyCollection<string>? grants) => ApiTokenScopes.AllowedFunctions(grants, Table);

    /// <summary>
    ///     What a domain requires of the person, read from its controller (no duplicated rule): roles of the [Authorize] and function
    ///     check ([Function], same rule as <see cref="FunctionGuard.MayPass" />). "Measurements" follows <c>/metrics</c>: role
    ///     <see cref="Entities.Constants.UserRoles.ReadMetrics" /> and "Audit log" on everything; otherwise the right is neither offered nor accepted.
    /// </summary>
    private static readonly Dictionary<string, (string[] Roles, Auth.FunctionAttribute? Function)> _DomainRules = new(StringComparer.Ordinal)
    {
        ["metrics"] = ClassRule(typeof(Controllers.MetricsController))
    };

    private static (string[] Roles, Auth.FunctionAttribute? Function) ClassRule(Type controller) =>
        (controller.GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()?.Roles?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         ?? throw new InvalidOperationException($"{controller.Name} : rôles attendus sur la classe."), controller.GetCustomAttribute<Auth.FunctionAttribute>());

    /// <summary>
    ///     Is the right (<c>domaine:r</c>, <c>domaine:w</c>) allowed to the person (their roles, their rights <paramref name="grants" />)? True
    ///     for any domain without requirement; a domain with a function check and no known rights: refused.
    /// </summary>
    public static bool RolesAllow(string grant, IReadOnlyCollection<string> roles, IReadOnlyList<AccessGrant> grants)
    {
        var cut = grant.LastIndexOf(':');
        var domain = cut > 0 ? grant[..cut] : grant;
        if (!_DomainRules.TryGetValue(domain, out var rule))
            return true;
        var functions = grants.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
        // A function role ("Wilco.AuditRead") also applies through an assignment: the function held.
        return rule.Roles.Any(r => roles.Contains(r) || (r.StartsWith(Entities.Constants.UserRoles.FunctionPrefix, StringComparison.Ordinal)
                                                         && functions.Contains(r[Entities.Constants.UserRoles.FunctionPrefix.Length..])))
               && (rule.Function is null || FunctionGuard.MayPass(rule.Function, grants));
    }

    /// <summary>Rights offered: those the functions allow, minus those of a domain the person would not pass.</summary>
    public static IReadOnlyList<string> Offered(IReadOnlyList<AccessGrant> grants, IReadOnlyCollection<string> roles) =>
        [.. ApiTokenScopes.Available(grants.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal), Table).Where(g => RolesAllow(g, roles, grants))];

    private static IReadOnlyDictionary<(string Domain, ApiTokenLevel Level), IReadOnlySet<string>> BuildTable()
    {
        var table = new Dictionary<(string, ApiTokenLevel), HashSet<string>>();
        foreach (var controller in Controllers)
        {
            if (ApiTokenScopes.DomainOfController(controller.Name) is not { } domain)
                continue;
            var classFunction = controller.GetCustomAttribute<FunctionAttribute>();
            foreach (var action in Actions(controller))
            {
                if ((action.GetCustomAttribute<FunctionAttribute>() ?? classFunction) is not { } function)
                    continue;
                var key = (domain, IsWrite(action) ? ApiTokenLevel.Write : ApiTokenLevel.Read);
                if (!table.TryGetValue(key, out var set))
                    table[key] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(function.Function);
                if (function.Or is { } or)
                    set.Add(or);
            }
        }

        foreach (var (key, functions) in ApiTokenScopes.ExtraFunctions)
        {
            if (!table.TryGetValue(key, out var set))
                table[key] = set = new HashSet<string>(StringComparer.Ordinal);
            set.UnionWith(functions);
        }

        return table.ToDictionary(p => p.Key, p => (IReadOnlySet<string>)p.Value);
    }
}

/// <summary>
///     Refuses (403) a restricted token the action of a domain or level it does not have, before any other check; a refusal is
///     recorded by the refusal audit (<see cref="Middleware.SecurityAuditMiddleware" />). A session without a token (browser) is never
///     judged here, as everywhere else only its roles count: otherwise free commands would be refused to it ("This token does not have this right").
/// </summary>
internal sealed class ApiTokenScopeFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor action
            && PersonalTokenAuthenticationHandler.IsTokenRequest(context.HttpContext)
            && !ApiTokenScopeMap.AllowsAction(ApiTokenScopeMap.Grants(context.HttpContext), action.ControllerTypeInfo, action.MethodInfo, context.RouteData.Values["tool"]?.ToString()))
        {
            context.Result = new ObjectResult(ApiResponse<object>.Fail(new ErrorDetail { Code = ApiErrorCodes.Forbidden, Message = Messages.Error_ApiToken_Scope }))
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
            return;
        }

        await next();
    }
}
