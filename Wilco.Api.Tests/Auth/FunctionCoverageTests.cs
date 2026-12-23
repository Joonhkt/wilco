using System.Reflection;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     "Every function accounted for": every action of every API controller is attached to a catalog function
///     (or declared open to any signed-in person), its set of roles admits the role derived from that function, and the scope
///     check finds its route parameters. A route added without a function fails this test.
/// </summary>
[TestFixture]
public sealed class FunctionCoverageTests
{
    private static IReadOnlyList<(Type Controller, MethodInfo Action)> Actions() =>
    [
        .. typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
                .Select(m => (t, m)))
    ];

    private static FunctionAttribute? FunctionOf(Type controller, MethodInfo action) =>
        action.GetCustomAttribute<FunctionAttribute>() ?? controller.GetCustomAttribute<FunctionAttribute>();

    private static bool IsOpen(Type controller, MethodInfo action) =>
        action.GetCustomAttribute<AnyAuthenticatedAttribute>() is not null || controller.GetCustomAttribute<AnyAuthenticatedAttribute>() is not null;

    private static string Name((Type Controller, MethodInfo Action) a) => $"{a.Controller.Name}.{a.Action.Name}";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("EveryAction_ShouldAdmitTheRolesDerivedFromItsFunction", EveryAction_ShouldAdmitTheRolesDerivedFromItsFunction),
            ("ScopeChecks_ShouldFindTheirRouteParameters", ScopeChecks_ShouldFindTheirRouteParameters),
            ("WriteActions_ShouldCheckAFunctionThatWritesOrIsAdministration", WriteActions_ShouldCheckAFunctionThatWritesOrIsAdministration),
            ("EveryAction_ShouldBeAttachedToAFunctionOfTheCatalog", EveryAction_ShouldBeAttachedToAFunctionOfTheCatalog),
            ("Actions_ShouldBeFound", Actions_ShouldBeFound));

        void EveryAction_ShouldAdmitTheRolesDerivedFromItsFunction()
        {
            var refused = new List<string>();
            foreach (var (controller, action) in Actions())
            {
                if (FunctionOf(controller, action) is not { } function)
                    continue;
                // A person who has only this function (and what it implies) must pass every [Authorize] of the action.
                var derived = FunctionCatalog.Expand([function.Function]).Select(UserRoles.Of).ToHashSet(StringComparer.Ordinal);
                var gates = controller.GetCustomAttributes<AuthorizeAttribute>().Concat(action.GetCustomAttributes<AuthorizeAttribute>())
                    .Where(g => !string.IsNullOrEmpty(g.Roles));
                refused.AddRange(gates.Where(g => !g.Roles!.Split(',').Any(derived.Contains))
                    .Select(g => $"{controller.Name}.{action.Name} : {g.Roles} n'admet pas {function.Function}"));
            }

            Assert.That(refused, Is.Empty);
        }

        void ScopeChecks_ShouldFindTheirRouteParameters()
        {
            var wrong = new List<string>();
            foreach (var (controller, action) in Actions())
            {
                if (FunctionOf(controller, action) is not { Check: not (FunctionCheck.Role or FunctionCheck.Everything or FunctionCheck.AnyPbs) } function)
                    continue;
                var template = string.Join("/", controller.GetCustomAttribute<RouteAttribute>()?.Template,
                    action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.Template);
                // PBS server: its {id}, and its {store} when the check targets the datastore.
                if (function.Check is FunctionCheck.Pbs or FunctionCheck.InPbs)
                {
                    foreach (var name in new[] { function.PbsRoute, function.StoreRoute }.OfType<string>())
                    {
                        if (!template.Contains("{" + name + "}", StringComparison.Ordinal))
                            wrong.Add($"{controller.Name}.{action.Name} : pas de {{{name}}} dans {template}");
                    }

                    continue;
                }

                if (!template.Contains("{" + function.DatacenterRoute, StringComparison.Ordinal))
                    wrong.Add($"{controller.Name}.{action.Name} : pas de {{{function.DatacenterRoute}}} dans {template}");
                if (function.Check == FunctionCheck.Guest && !template.Contains("{" + function.VmIdRoute, StringComparison.Ordinal))
                    wrong.Add($"{controller.Name}.{action.Name} : pas de {{{function.VmIdRoute}}} dans {template}");
                if (function.Check == FunctionCheck.Node && !template.Contains("{" + (function.OsdRoute ?? function.NodeRoute), StringComparison.Ordinal))
                    wrong.Add($"{controller.Name}.{action.Name} : pas de {{{function.OsdRoute ?? function.NodeRoute}}} dans {template}");
            }

            Assert.That(wrong, Is.Empty);
        }

        void WriteActions_ShouldCheckAFunctionThatWritesOrIsAdministration()
        {
            // A write (POST, PUT, DELETE) attached to "see the infrastructure" would be an operation given to read-only.
            var reading = Actions()
                .Where(a => !IsOpen(a.Controller, a.Action) && a.Action.GetCustomAttributes<HttpMethodAttribute>().Any(h => !h.HttpMethods.Contains("GET")))
                .Where(a => a.Action.GetCustomAttribute<ReadOnlyActionAttribute>() is null)
                .Where(a => FunctionOf(a.Controller, a.Action)?.Function is Capabilities.Infrastructure or Capabilities.Pbs)
                .Select(Name)
                .ToList();

            Assert.That(reading, Is.Empty);
        }

        void EveryAction_ShouldBeAttachedToAFunctionOfTheCatalog()
        {
            var missing = Actions().Where(a => !IsOpen(a.Controller, a.Action) && FunctionOf(a.Controller, a.Action) is null).Select(Name).ToList();
            var unknown = Actions().Where(a => FunctionOf(a.Controller, a.Action) is { } f && !FunctionCatalog.IsKnown(f.Function)).Select(Name).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(missing, Is.Empty, "actions sans [Function] ni [AnyAuthenticated] : rattachez-les à une fonction du catalogue");
                Assert.That(unknown, Is.Empty, "fonctions absentes du catalogue");
            });
        }

        void Actions_ShouldBeFound()
        {
            Assert.That(Actions(), Has.Count.GreaterThan(80), "les contrôleurs de l'API sont découverts");
        }
    }
}
