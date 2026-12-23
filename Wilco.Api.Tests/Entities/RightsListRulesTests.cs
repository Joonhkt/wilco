using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>List of the Permissions page: local account without a role in "No permissions", source of same-named groups.</summary>
[TestFixture]
public sealed class RightsListRulesTests
{
    private static UserDto User(string id, params string[] groups) => new() { Id = id, Login = id, DisplayName = id, GroupIds = groups };

    private static AssignmentDto Grant(PrincipalType type, string id) => new() { PrincipalType = type, PrincipalId = id, Profile = "LectureInfra" };

    [Test]
    public void HasNoRole_ShouldCountOwnAndGroupRoles()
    {
        AssignmentDto[] assignments = [Grant(PrincipalType.User, "ana"), Grant(PrincipalType.Group, "support")];

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.HasNoRole(User("ana"), assignments), Is.False);
            Assert.That(RightsListRules.HasNoRole(User("bob", "support"), assignments), Is.False, "par son groupe");
            Assert.That(RightsListRules.HasNoRole(User("eve", "compta"), assignments), Is.True);
        });
    }

    [Test]
    public void GroupTitle_WhenTwoGroupsShareAName_ShouldShowTheirSource()
    {
        GroupDto entra = new() { Id = "g1", Name = "Support", SourceLabel = "Entra ID" }, local = new() { Id = "g2", Name = "support" },
            other = new() { Id = "g3", Name = "Compta" };
        GroupDto[] groups = [entra, local, other];
        static string Source(GroupDto g) => g.SourceLabel is { Length: > 0 } s ? s : "local";

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.GroupTitle(entra, groups, Source), Is.EqualTo("Support · Entra ID"));
            Assert.That(RightsListRules.GroupTitle(local, groups, Source), Is.EqualTo("support · local"));
            Assert.That(RightsListRules.GroupTitle(other, groups, Source), Is.EqualTo("Compta"));
        });
    }

    [Test]
    public void CreatedAccount_WhenRequestCarriesTheLogin_ShouldShowTheLoginNotTheDisplayName()
    {
        UserDto known = new() { Id = "8f0c", Login = "ana.dupont", DisplayName = "Ana Dupont" };

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.CreatedAccount([], "sophie.laurent", "Sophie Laurent").Login, Is.EqualTo("sophie.laurent"));
            Assert.That(RightsListRules.CreatedAccount([known], "ana.dupont", "Ana Dupont"), Is.SameAs(known), "trouvé par son login");
            Assert.That(RightsListRules.CreatedAccount([known], "8f0c", "Ana Dupont"), Is.SameAs(known), "trouvé par son id");
        });
    }

    [Test]
    public void GroupMembers_WhenGroupIsMissing_ShouldBeEmpty()
    {
        GroupDto[] groups = [new() { Id = "g1", Name = "Support", MemberIds = ["ana"] }];

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.GroupMembers(groups, "g1"), Is.EquivalentTo(new[] { "ana" }));
            Assert.That(RightsListRules.GroupMembers([], "g1"), Is.Empty);
        });
    }

    [Test]
    public void FindAccount_WhenAccountIsUnknownOrAmbiguous_ShouldSelectNobody()
    {
        UserDto[] users =
        [
            new() { Id = "u1", Login = "ana", DisplayName = "Ana Lopez" }, new() { Id = "u2", Login = "bob", DisplayName = "Dupont" },
            new() { Id = "u3", Login = "carl", DisplayName = "Dupont" }
        ];
        ExternalPersonDto[] people = [new() { Id = "p1", Login = "eve@corp", DisplayName = "Eve Martin" }];

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.FindAccount("u2", users, people), Is.EqualTo("u2"), "id interne");
            Assert.That(RightsListRules.FindAccount("ANA", users, people), Is.EqualTo("u1"), "login");
            Assert.That(RightsListRules.FindAccount("eve martin", users, people), Is.EqualTo("p1"), "nom affiché d'une personne venue");
            Assert.That(RightsListRules.FindAccount("inconnu", users, people), Is.Null, "jamais la première personne");
            Assert.That(RightsListRules.FindAccount("Dupont", users, people), Is.Null, "deux personnes : aucune");
            Assert.That(RightsListRules.FindAccount(" ", users, people), Is.Null);
        });
    }
}
