using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AdminScopeRulesTests
{
    private static AssignmentDto Assign(long id, ScopeType scope, string? scopeId = null, string profile = Profiles.AdminInfra, string principal = "u1") => new()
    {
        Id = id, PrincipalType = PrincipalType.User, PrincipalId = principal, Profile = profile, ScopeType = scope, ScopeId = scopeId
    };

    private static HashSet<string> Set(params string[] values) => [.. values];

    private static List<SelectOption<string>> Options(bool globalChecked = false) =>
    [
        new(AdminScopeRules.Global, "Global") { Apart = true },
        new("lyon", "Lyon") { Disabled = globalChecked },
        new("paris", "Paris") { Disabled = globalChecked }
    ];

    [Test]
    public void CheckAllChoice_WhenNothingChecked_ShouldCheckEveryDatacenterButNotGlobal()
    {
        var updated = SelectionRules.CheckAllChoice<string>(Set(), Options());

        Assert.That(updated, Is.EquivalentTo(new[] { "lyon", "paris" }));
        Assert.That(updated, Does.Not.Contain(AdminScopeRules.Global));
    }

    [Test]
    public void CheckAllChoice_WhenGlobalChecked_ShouldAddNoDatacenter()
    {
        var updated = SelectionRules.CheckAllChoice<string>(Set(AdminScopeRules.Global), Options(true));

        Assert.That(updated, Is.EquivalentTo(new[] { AdminScopeRules.Global }));
    }

    [Test]
    public void UncheckAllChoice_WhenNotSearching_ShouldClearEverythingIncludingGlobal()
    {
        Assert.That(SelectionRules.UncheckAllChoice<string>(Set(AdminScopeRules.Global, "lyon"), Options(), searching: false), Is.Empty);
    }

    [Test]
    public void UncheckAllChoice_WhenSearching_ShouldClearOnlyTheFoundValues()
    {
        var found = Options().Where(o => o.Value == "lyon").ToList();

        Assert.That(SelectionRules.UncheckAllChoice<string>(Set("lyon", "paris"), found, searching: true), Is.EquivalentTo(new[] { "paris" }));
    }

    [Test]
    public void ToggleChoice_WhenAllChecked_ShouldNotFallBackToNoFilter()
    {
        var updated = SelectionRules.ToggleChoice<string>(Set("lyon"), "paris");

        Assert.That(updated, Is.EquivalentTo(new[] { "lyon", "paris" }));
    }

    [Test]
    public void Normalize_WhenGlobalJustChecked_ShouldKeepGlobalAlone()
    {
        var updated = AdminScopeRules.Normalize(Set("lyon"), Set("lyon", AdminScopeRules.Global));

        Assert.That(updated, Is.EquivalentTo(new[] { AdminScopeRules.Global }));
    }

    [Test]
    public void Normalize_WhenGlobalAlreadyCheckedAndADatacenterClicked_ShouldIgnoreTheDatacenter()
    {
        var updated = AdminScopeRules.Normalize(Set(AdminScopeRules.Global), Set(AdminScopeRules.Global, "lyon"));

        Assert.That(updated, Is.EquivalentTo(new[] { AdminScopeRules.Global }));
    }

    [Test]
    public void Normalize_WhenGlobalUnchecked_ShouldKeepTheDatacenters()
    {
        Assert.That(AdminScopeRules.Normalize(Set(AdminScopeRules.Global), Set()), Is.Empty);
    }

    [Test]
    public void Current_WhenMixedAssignments_ShouldKeepOnlyThisPrincipalsAdminInfraScopes()
    {
        var list = new[]
        {
            Assign(1, ScopeType.Datacenter, "lyon"), Assign(2, ScopeType.All, profile: Profiles.SupportClient),
            Assign(3, ScopeType.Datacenter, "paris", principal: "u2"), Assign(4, ScopeType.All)
        };

        Assert.That(AdminScopeRules.Current(list, PrincipalType.User, "u1"), Is.EquivalentTo(new[] { "lyon", AdminScopeRules.Global }));
    }

    [Test]
    public void RemovesOwnGlobal_WhenSelfUnchecksGlobalForADatacenter_ShouldRefuse()
    {
        var change = AdminScopeRules.Diff([Assign(1, ScopeType.All)], Set("paris"));

        Assert.Multiple(() =>
        {
            Assert.That(AdminScopeRules.RemovesOwnGlobal(change, "user:u1"), Is.True);
            Assert.That(AdminScopeRules.RemovesOwnGlobal(change, "user:u2"), Is.False);
        });
    }

    [Test]
    public void RemovesOwnGlobal_WhenSelfUnchecksGlobalOfOwnGroup_ShouldRefuseUnlessAnotherSourceStays()
    {
        var group = new AssignmentDto
        {
            Id = 5, PrincipalType = PrincipalType.Group, PrincipalId = "g1", Profile = Profiles.AdminInfra, ScopeType = ScopeType.All
        };
        var change = AdminScopeRules.Diff([group], Set("paris"));

        Assert.Multiple(() =>
        {
            Assert.That(AdminScopeRules.RemovesOwnGlobal(change, "user:u1", ["g1"], [group]), Is.True);
            Assert.That(AdminScopeRules.RemovesOwnGlobal(change, "user:u1", ["g2"], [group]), Is.False);
            Assert.That(AdminScopeRules.RemovesOwnGlobal(change, "user:u1", ["g1"], [group, Assign(1, ScopeType.All)]), Is.False);
        });
    }

    [Test]
    public void Diff_WhenTwoDatacentersCheckedFromNothing_ShouldAddTwoAndRemoveNone()
    {
        var change = AdminScopeRules.Diff([], Set("paris", "lyon"));

        Assert.That(change.Add, Is.EqualTo(new[] { "lyon", "paris" }));
        Assert.That(change.Remove, Is.Empty);
    }

    [Test]
    public void Diff_WhenGlobalChecked_ShouldAddOneGlobalAndRemoveTheDatacenters()
    {
        var existing = new[] { Assign(1, ScopeType.Datacenter, "lyon"), Assign(2, ScopeType.Datacenter, "paris") };

        var change = AdminScopeRules.Diff(existing, Set(AdminScopeRules.Global, "lyon"));

        Assert.That(change.Add, Is.EqualTo(new[] { AdminScopeRules.Global }));
        Assert.That(change.Remove.Select(a => a.Id), Is.EquivalentTo(new long[] { 1, 2 }));
    }

    [Test]
    public void Diff_WhenListUnchanged_ShouldBeEmpty()
    {
        var existing = new[] { Assign(1, ScopeType.Datacenter, "lyon"), Assign(2, ScopeType.All) };

        Assert.That(AdminScopeRules.Diff(existing, Set(AdminScopeRules.Global)).Remove.Select(a => a.Id), Is.EqualTo(new long[] { 1 }));
        Assert.That(AdminScopeRules.Diff(existing.Take(1), Set("lyon")).IsEmpty, Is.True);
    }

    [Test]
    public void Diff_WhenOneDatacenterUncheckedAndOneAdded_ShouldRemoveAndAddAccordingly()
    {
        var existing = new[] { Assign(1, ScopeType.Datacenter, "lyon"), Assign(2, ScopeType.Datacenter, "paris") };

        var change = AdminScopeRules.Diff(existing, Set("paris", "nice"));

        Assert.That(change.Add, Is.EqualTo(new[] { "nice" }));
        Assert.That(change.Remove.Select(a => a.Id), Is.EqualTo(new long[] { 1 }));
    }

    [Test]
    public void Request_WhenGlobalOrDatacenter_ShouldBeValidForAdminInfra()
    {
        var global = AdminScopeRules.Request(PrincipalType.User, "u1", AdminScopeRules.Global, null);
        var datacenter = AdminScopeRules.Request(PrincipalType.User, "u1", "lyon", "Lyon");

        Assert.That(global.ScopeType, Is.EqualTo(ScopeType.All));
        Assert.That(datacenter, Has.Property(nameof(AssignmentRequest.ScopeType)).EqualTo(ScopeType.Group).And.Property(nameof(AssignmentRequest.ScopeId)).EqualTo("dc:lyon"));
        Assert.That(RightsValidator.Assignment(global, null, null), Is.Null);
        Assert.That(RightsValidator.Assignment(datacenter, null, null), Is.Null);
    }

    [Test]
    public void Current_WhenGivenByTheBuiltInGroupOfADatacenter_ShouldTickThatDatacenter()
    {
        var current = AdminScopeRules.Current(
            [Assign(1, ScopeType.Group, "dc:lyon"), Assign(2, ScopeType.Datacenter, "paris"), Assign(3, ScopeType.Group, "9f1c")], PrincipalType.User, "u1");

        Assert.That(current, Is.EquivalentTo(new[] { "lyon", "paris" }));
    }

    [Test]
    public void Diff_WhenTheDatacenterWasGivenByItsGroup_ShouldNotGiveItAgain()
    {
        var change = AdminScopeRules.Diff([Assign(1, ScopeType.Group, "dc:lyon")], Set("lyon", "paris"));

        Assert.That(change.Add, Is.EqualTo(new[] { "paris" }));
        Assert.That(change.Remove, Is.Empty);
    }
}
