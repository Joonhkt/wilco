using System.Reflection;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     An action that only has the <c>Role</c> check on a scoped function (datacenter, pool, VM, client) leaves the
///     filtering to the code it calls. Its controller must therefore receive the caller or their scope (<see cref="ICurrentUserAccessor" />,
///     <see cref="IAccessContext" />, <see cref="IInfraScope" />), otherwise it appears below with proof that its service filters itself.
/// </summary>
[TestFixture]
public sealed class RoleActionsApplyScopeTests
{
    /// <summary>Controllers with no injected caller: their service injects <c>IAccessContext</c> and filters.</summary>
    private static readonly HashSet<string> _ServiceFilters = new(StringComparer.Ordinal)
    {
        nameof(Wilco.Api.Controllers.AvailabilityController), nameof(Wilco.Api.Controllers.BackupPlannerController),
        nameof(Wilco.Api.Controllers.DashboardController), nameof(Wilco.Api.Controllers.LoadReportController),
        nameof(Wilco.Api.Controllers.PrefetchController), nameof(Wilco.Api.Controllers.ReverseProxiesController),
        nameof(Wilco.Api.Controllers.LinksController)
    };

    private static readonly ScopeType[] _Narrow = [ScopeType.Datacenter, ScopeType.Vm, ScopeType.Pool, ScopeType.Client];

    [Test]
    public void RoleOnlyActions_OnScopedFunctions_ShouldApplyTheCallerScope()
    {
        var missing = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && !_ServiceFilters.Contains(t.Name))
            .Where(t => !t.GetConstructors()[0].GetParameters().Any(p => p.ParameterType == typeof(ICurrentUserAccessor)
                                                                         || p.ParameterType == typeof(IAccessContext) || p.ParameterType == typeof(IInfraScope)))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
                .Select(m => (Type: t, Function: m.GetCustomAttribute<FunctionAttribute>() ?? t.GetCustomAttribute<FunctionAttribute>(), Method: m)))
            .Where(a => a.Function is { Check: FunctionCheck.Role } f && _Narrow.Any(s => FunctionCatalog.ValidOn(f.Function, s)))
            .Select(a => $"{a.Type.Name}.{a.Method.Name} ({a.Function!.Function})")
            .ToList();

        Assert.That(missing, Is.Empty, "contrôle Role sur une fonction à périmètre sans appelant ni périmètre dans le contrôleur");
    }

    [Test]
    public void ServiceFilterExceptions_ShouldStillBeControllersWithoutCallerInjection()
    {
        // An exception that has become useless (the controller receives the caller) is removed from the list.
        var stale = typeof(Program).Assembly.GetTypes().Where(t => _ServiceFilters.Contains(t.Name))
            .Where(t => t.GetConstructors()[0].GetParameters().Any(p => p.ParameterType == typeof(ICurrentUserAccessor)
                                                                         || p.ParameterType == typeof(IAccessContext) || p.ParameterType == typeof(IInfraScope)))
            .Select(t => t.Name);

        Assert.That(stale, Is.Empty);
    }
}
