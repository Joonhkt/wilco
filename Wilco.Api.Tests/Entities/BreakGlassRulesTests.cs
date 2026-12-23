using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class BreakGlassRulesTests
{
    [Test]
    public void NewPassword_WhenDrawn_ShouldBeLongAndFollowThePolicy()
    {
        var passwords = Enumerable.Range(0, 50).Select(_ => BreakGlassRules.NewPassword("secours")).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(passwords, Has.All.Length.EqualTo(BreakGlassRules.PasswordLength));
            Assert.That(passwords.Select(p => PasswordPolicy.Validate(p, "secours")), Has.All.Null);
            Assert.That(passwords.Distinct().Count(), Is.EqualTo(passwords.Count), "tiré au hasard");
        });
    }

    [Test]
    public void Assignments_WhenBreakGlass_ShouldBeAdminInfraOnEverythingOnly()
    {
        var assignments = BreakGlassRules.Assignments("user:abc");

        Assert.That(assignments.Select(a => (a.PrincipalType, a.PrincipalId, a.Profile, a.ScopeType)),
            Is.EqualTo(new[] { (PrincipalType.User, "user:abc", Profiles.AdminInfra, ScopeType.All) }));
        Assert.That(AccessRules.IsBlocked(assignments), Is.False);
    }

    [TestCase(0, false, TestName = "DeleteRefusal_WhenNone_ShouldRefuse")]
    [TestCase(1, false, TestName = "DeleteRefusal_WhenLastOne_ShouldRefuse")]
    [TestCase(2, true, TestName = "DeleteRefusal_WhenAnotherRemains_ShouldAllow")]
    public void DeleteRefusal_WhenCounted_ShouldKeepTheLastOne(int count, bool allowed) =>
        Assert.That(BreakGlassRules.DeleteRefusal(count) is null, Is.EqualTo(allowed));
}
