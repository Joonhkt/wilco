using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Grant a role" quick line: "All" or object groups, one assignment per box.</summary>
[TestFixture]
public sealed class GrantScopeRulesTests
{
    private static HashSet<string> Set(params string[] values) => [.. values];

    private static ObjectGroupDto Group(string id, string name) => new() { Id = id, Name = name };

    [Test]
    public void Normalize_WhenAllIsTickedAfterGroups_ShouldKeepAllAlone()
    {
        Assert.That(GrantScopeRules.Normalize(Set(GrantScopeRules.GroupKey("dev")), Set(GrantScopeRules.GroupKey("dev"), GrantScopeRules.All)), Is.EquivalentTo(new[] { GrantScopeRules.All }));
    }

    [Test]
    public void Normalize_WhenAGroupIsTickedWhileAllIsTicked_ShouldDropAll()
    {
        var key = GrantScopeRules.GroupKey("dev");

        Assert.That(GrantScopeRules.Normalize(Set(GrantScopeRules.All), Set(GrantScopeRules.All, key)), Is.EquivalentTo(new[] { key }));
    }

    [Test]
    public void Normalize_WhenEverythingIsUnticked_ShouldLeaveNothing()
    {
        Assert.That(GrantScopeRules.Normalize(Set(GrantScopeRules.All), Set()), Is.Empty);
    }

    [Test]
    public void Requests_WhenGroupsAreTicked_ShouldGiveOneAssignmentPerGroupNamedAfterIt()
    {
        var requests = GrantScopeRules.Requests(PrincipalType.User, "u1", Profiles.OperateurInfra,
            [GrantScopeRules.GroupKey("g2"), GrantScopeRules.GroupKey("g1")], [Group("g1", "dev"), Group("g2", "web-acme")], [], []);

        Assert.That(requests.Select(r => (r.ScopeType, r.ScopeId, r.ScopeLabel)), Is.EqualTo(new[]
        {
            (ScopeType.Group, (string?)"g1", (string?)"dev"), (ScopeType.Group, "g2", "web-acme")
        }));
        Assert.That(requests, Has.All.Property(nameof(AssignmentRequest.Profile)).EqualTo(Profiles.OperateurInfra));
    }

    [Test]
    public void Requests_WhenTheRoleIsAlreadyGivenOnAGroup_ShouldSkipIt()
    {
        var already = new AssignmentDto { Id = 1, PrincipalType = PrincipalType.User, PrincipalId = "u1", Profile = Profiles.OperateurInfra, ScopeType = ScopeType.Group, ScopeId = "g1" };

        var requests = GrantScopeRules.Requests(PrincipalType.User, "u1", Profiles.OperateurInfra,
            [GrantScopeRules.GroupKey("g1"), GrantScopeRules.GroupKey("g2")], [Group("g1", "dev"), Group("g2", "web")], [], [already]);

        Assert.That(requests.Select(r => r.ScopeId), Is.EqualTo(new[] { "g2" }));
    }

    [Test]
    public void Requests_WhenAllOrLaboOrAnUnknownGroupIsTicked_ShouldSkipTheUnknown()
    {
        var requests = GrantScopeRules.Requests(PrincipalType.Group, "g9", Profiles.LectureInfra,
            [GrantScopeRules.All, GrantScopeRules.Labo, GrantScopeRules.GroupKey("fantome")], [], [], []);

        Assert.That(requests.Select(r => r.ScopeType), Is.EquivalentTo(new[] { ScopeType.All, ScopeType.Labo }));
        Assert.That(requests, Has.All.Property(nameof(AssignmentRequest.ScopeId)).Null);
    }

    [Test]
    public void Offered_WhenTheRoleGivesDatacenterPoolAndVmScopes_ShouldOnlyOfferAllGroupsClientAndLabo()
    {
        var offered = GrantScopeRules.Offered([ScopeType.Vm, ScopeType.All, ScopeType.Pool, ScopeType.Group, ScopeType.Datacenter, ScopeType.Labo]);

        Assert.That(offered, Is.EqualTo(new[] { ScopeType.All, ScopeType.Group, ScopeType.Labo }));
    }

    [Test]
    public void QuickScopes_WhenTheRoleIsBlockedOrUnknown_ShouldOfferAllOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RightsLabelRules.QuickScopes(Profiles.Bloque, []), Is.EqualTo(new[] { ScopeType.All }));
            Assert.That(RightsLabelRules.QuickScopes("inconnu", []), Is.EqualTo(new[] { ScopeType.All }));
            Assert.That(RightsLabelRules.QuickScopes(Profiles.AdminInfra, []), Is.EqualTo(new[] { ScopeType.All, ScopeType.Group }));
        });
    }

    [Test]
    public void ByRole_WhenARoleIsGivenOnTwoGroups_ShouldMakeOneRow()
    {
        AssignmentDto A(long id, string profile, string scope) => new() { Id = id, PrincipalId = "u1", Profile = profile, ScopeType = ScopeType.Group, ScopeId = scope };

        var rows = GrantScopeRules.ByRole([A(1, Profiles.OperateurInfra, "g1"), A(2, Profiles.LectureInfra, "g3"), A(3, Profiles.OperateurInfra, "g2")]);

        Assert.That(rows.Select(r => (r.Key, r.Count())), Is.EqualTo(new[] { (Profiles.OperateurInfra, 2), (Profiles.LectureInfra, 1) }));
    }
}
