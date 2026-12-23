using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

public sealed class GrantCeilingRulesTests
{
    private static AccessGrant On(string function, ScopeType scope = ScopeType.All, string? id = null) => new(function, scope, id, null);

    private static IReadOnlyList<AccessGrant> FullAdmin() =>
        AccessRules.Grants([new AssignmentDto { PrincipalId = "a", Profile = Profiles.AdminInfra }], FunctionCatalog.DefaultRoleFunctions);

    [Test]
    public void Missing_WhenCallerHoldsTheFunctionOnAll_ShouldBeEmpty() =>
        Assert.That(GrantCeilingRules.Missing([On(Capabilities.VmPower)], [On(Capabilities.VmPower, ScopeType.Pool, "dc1/acme")]), Is.Empty);

    [Test]
    public void Missing_WhenWantedScopeIsInsideTheCallerScope_ShouldBeEmpty() =>
        Assert.That(GrantCeilingRules.Missing([On(Capabilities.VmPower, ScopeType.Datacenter, "dc1")], [On(Capabilities.VmPower, ScopeType.Pool, "dc1/acme")]),
            Is.Empty);

    [Test]
    public void Missing_WhenWantedScopeIsOutsideTheCallerScope_ShouldNameTheFunction()
    {
        var caller = new[] { On(Capabilities.VmPower, ScopeType.Datacenter, "dc1") };

        Assert.Multiple(() =>
        {
            Assert.That(GrantCeilingRules.Missing(caller, [On(Capabilities.VmPower, ScopeType.Pool, "dc2/acme")]), Is.EqualTo(new[] { Capabilities.VmPower }));
            Assert.That(GrantCeilingRules.Missing(caller, [On(Capabilities.VmPower)]), Is.EqualTo(new[] { Capabilities.VmPower }), "wider than his own");
        });
    }

    [Test]
    public void Missing_WhenCallerIsFullAdmin_ShouldBeEmpty() =>
        Assert.That(GrantCeilingRules.Missing(FullAdmin(), [On(Capabilities.Arming), On(Capabilities.Administration)]), Is.Empty);

    [Test]
    public void MissingFunctions_WhenRoleHoldsAFunctionTheCallerLacks_ShouldNameIt()
    {
        var caller = new[] { On(Capabilities.RightsManage) };

        Assert.Multiple(() =>
        {
            Assert.That(GrantCeilingRules.MissingFunctions(caller, [Capabilities.Arming, Capabilities.RightsManage]), Does.Contain(Capabilities.Arming));
            Assert.That(GrantCeilingRules.MissingFunctions(caller, [Capabilities.RightsManage]), Is.Empty);
            Assert.That(GrantCeilingRules.MissingFunctions(FullAdmin(), [Capabilities.Arming]), Is.Empty);
        });
    }

    [Test]
    public void Reason_WhenRightsManagerLooksAtAdminInfra_ShouldExplainAndCountTheRest()
    {
        var reason = GrantCeilingRules.Reason([On(Capabilities.RightsManage)], Profiles.AdminInfra, []);

        Assert.Multiple(() =>
        {
            Assert.That(reason, Does.StartWith(Messages.Rights_Error_CeilingGive.Split('{')[0]));
            Assert.That(reason, Does.Match(@"\+\d+\.$"));
            Assert.That(GrantCeilingRules.Reason(null, Profiles.AdminInfra, []), Is.Null, "no caller rights read: nothing greyed");
        });
    }

    [Test]
    public void RoleOption_WhenCallerCannotGiveTheRole_ShouldBeDisabledWithReason()
    {
        var caller = new[] { On(Capabilities.RightsManage) };
        var denied = GrantCeilingRules.RoleOption(caller, new RoleDto { Id = "r1", Name = "Escalade", Functions = [Capabilities.Arming] });
        var allowed = GrantCeilingRules.RoleOption(caller, new RoleDto { Id = "r2", Name = "Droits", Functions = [Capabilities.RightsManage] });

        Assert.Multiple(() =>
        {
            Assert.That(denied.Disabled, Is.True);
            Assert.That(denied.Title, Does.Contain(FunctionCatalog.Find(Capabilities.Arming)!.Label));
            Assert.That(allowed.Disabled, Is.False);
        });
    }
}
