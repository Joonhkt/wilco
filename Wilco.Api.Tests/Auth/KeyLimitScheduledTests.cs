using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     A job scheduled by a key (maintenance, action schedule, automatic deletion of a snapshot)
///     recomputes at the set time the person's rights without the key's limit. Nothing more than the key allows comes out of it: the function
///     checked again at the set time is the one the key's request had to pass (limit included), and the limit only removes whole
///     functions (same scope for a kept function). These tests hold both conditions.
/// </summary>
[TestFixture]
public sealed class KeyLimitScheduledTests
{
    [Test]
    public void LimitedTo_WhenTheFunctionIsInTheKey_ShouldKeepThePersonsWholeScopeForIt()
    {
        var person = new EffectiveAccessDto
        {
            PrincipalId = "user:p",
            Grants =
            [
                new AccessGrant(Capabilities.NodesMaintenance, ScopeType.Datacenter, "dc-a", null),
                new AccessGrant(Capabilities.VmSnapshotsDelete, ScopeType.Pool, AccessRules.PoolScopeId("dc-b", "acme"), null),
                new AccessGrant(Capabilities.VmPower, ScopeType.All, null, null)
            ]
        };
        var limited = AccessRules.LimitedTo(person, new HashSet<string>([Capabilities.NodesMaintenance, Capabilities.VmSnapshotsDelete], StringComparer.Ordinal));

        Assert.Multiple(() =>
        {
            foreach (var function in new[] { Capabilities.NodesMaintenance, Capabilities.VmSnapshotsDelete })
            {
                var (full, key) = (AccessScope.Of(person.Grants, function), AccessScope.Of(limited.Grants, function));
                Assert.That(key.CoversDatacenter("dc-a"), Is.EqualTo(full.CoversDatacenter("dc-a")), function);
                Assert.That(key.CoversGuest("dc-b", 101, "acme"), Is.EqualTo(full.CoversGuest("dc-b", 101, "acme")), function);
                Assert.That(key.IsEverything, Is.EqualTo(full.IsEverything), function);
            }

            Assert.That(AccessScope.Of(limited.Grants, Capabilities.VmPower).IsEmpty, Is.True, "fonction hors de la clé : retirée en entier");
        });
    }

    [Test]
    public void Schedules_WhenMadeByAKey_ShouldRequireTheFunctionTheirRunRechecks()
    {
        var maintenance = typeof(MaintenanceController).GetMethod(nameof(MaintenanceController.ScheduleAsync))!.GetCustomAttribute<FunctionAttribute>();
        var root = RepositoryFiles.RepositoryRoot();
        string Source(params string[] path) => File.ReadAllText(Path.Combine([root, "Wilco.Api", .. path]));

        Assert.Multiple(() =>
        {
            // Scheduled maintenance: NodesMaintenance at request time (key limit included) and at the set time.
            Assert.That(maintenance?.Function, Is.EqualTo(Capabilities.NodesMaintenance));
            Assert.That(Source("Services", "MaintenanceScheduleService.cs"), Does.Contain("AccessScope.Of(rights.Grants, Capabilities.NodesMaintenance)"));
            // "Delete after" snapshot: VmSnapshotsDelete checked at request time; a key that starts a package update has it too.
            Assert.That(Source("Controllers", "GuestsController.cs"), Does.Contain("EnsureOnGuestAsync(Capabilities.VmSnapshotsDelete"));
            Assert.That(ApiTokenScopeMap.AllowedFunctions(["updates:w"]), Does.Contain(Capabilities.VmConfig).And.Contain(Capabilities.VmSnapshotsDelete));
            Assert.That(Source("Services", "SnapshotExpiryService.cs"), Does.Contain("AccessScope.Of(rights.Grants, Capabilities.VmSnapshotsDelete)"));
            // Action schedule: each action reviewed (RequireSteps) at creation, at modification (CheckAsync) and on resume,
            // with the same function as the run (ActionScheduleRules.Capability).
            var planner = Source("Services", "ActionPlannerService.cs");
            Assert.That(planner.Split("RequireSteps(").Length - 1, Is.GreaterThanOrEqualTo(3), "définition, CheckAsync, reprise");
            Assert.That(Source("Services", "ActionPlanRunner.cs"), Does.Contain("ActionScheduleRules.Capability(s.Kind)"));
        });
    }
}
