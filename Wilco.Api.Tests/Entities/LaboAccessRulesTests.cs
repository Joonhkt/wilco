using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Lab per datacenter: where "Use the lab" applies according to what the person has been given.</summary>
[TestFixture]
public sealed class LaboAccessRulesTests
{
    private static AccessGrant G(ScopeType scope, string? id) => new(Capabilities.LaboUse, scope, id, null);

    [Test]
    public void CanUse_WhenGivenOnAllOrTheLaboScope_ShouldCoverEveryDatacenter()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LaboAccessRules.CanUse([G(ScopeType.All, null)], "dc2"), Is.True);
            Assert.That(LaboAccessRules.CanUse([G(ScopeType.Labo, null)], "dc2"), Is.True);
        });
    }

    [Test]
    public void CanUse_WhenGivenByAMemberDatacenter_ShouldCoverThatDatacenterOnly()
    {
        var grants = new[] { G(ScopeType.Datacenter, "dc1") };

        Assert.Multiple(() =>
        {
            Assert.That(LaboAccessRules.CanUse(grants, "dc1"), Is.True);
            Assert.That(LaboAccessRules.CanUse(grants, "dc2"), Is.False);
        });
    }

    [Test]
    public void CanSee_WhenOnlyAnEnvironmentIsAMember_ShouldOpenThatEnvironmentAndNotCreation()
    {
        var grants = new[] { G(ScopeType.LaboEnvironment, "env1") };

        Assert.Multiple(() =>
        {
            Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env1"), Is.True);
            Assert.That(LaboAccessRules.CanSee(grants, "dc1", "env2"), Is.False);
            Assert.That(LaboAccessRules.CanUse(grants, "dc1"), Is.False);
        });
    }

    [Test]
    public void CanUse_WhenNothingIsGranted_ShouldRefuse()
    {
        Assert.That(LaboAccessRules.CanUse([], "dc1"), Is.False);
    }

    [Test]
    public void LaboProfiles_WhenTheRoleIsOnAGroupWithADatacenter_ShouldCountForTheLaboQuota()
    {
        var groups = new Dictionary<string, ObjectGroupDto>
        {
            ["g"] = new() { Id = "g", Name = "g", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = "dc1" }] },
            ["p"] = new() { Id = "p", Name = "p", Members = [new ObjectGroupMemberDto { Type = ObjectMemberType.Pool, Id = "dc1/x" }] }
        };
        var assignments = new[]
        {
            new AssignmentDto { PrincipalId = "u", Profile = Profiles.Developpeur, ScopeType = ScopeType.Group, ScopeId = "g" },
            new AssignmentDto { PrincipalId = "u", Profile = Profiles.SupportClient, ScopeType = ScopeType.Group, ScopeId = "p" }
        };

        Assert.That(AccessRules.LaboProfiles(assignments, groups), Is.EqualTo(new[] { Profiles.Developpeur }));
    }
}
