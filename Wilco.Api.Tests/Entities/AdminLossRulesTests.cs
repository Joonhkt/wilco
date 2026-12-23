using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AdminLossRulesTests
{
    private const string Custom = "role-perso";

    private static AdminSnapshot State(params AssignmentDto[] assignments) => new()
    {
        Assignments = assignments,
        People =
        [
            new AdminSnapshotPerson("anne", "Anne", true, ["g-admin"], []),
            new AdminSnapshotPerson("bruno", "Bruno", true, [], []),
            new AdminSnapshotPerson("ext-carla", "Carla", true, [], ["AAD-ADMINS"])
        ],
        GroupLinks = new Dictionary<string, string?> { ["g-admin"] = null, ["g-annuaire"] = "aad-admins" },
        RoleFunctions = new Dictionary<string, IReadOnlyList<string>> { [Custom] = [Capabilities.RightsManage] }
    };

    private static AssignmentDto User(long id, string who, string profile, ScopeType scope = ScopeType.All) =>
        new() { Id = id, PrincipalType = PrincipalType.User, PrincipalId = who, Profile = profile, ScopeType = scope };

    private static AssignmentDto Group(long id, string group, string profile) =>
        new() { Id = id, PrincipalType = PrincipalType.Group, PrincipalId = group, Profile = profile, ScopeType = ScopeType.All };

    private static string[] Losers(AdminSnapshot before, AdminSnapshot after) => [.. AdminLossRules.Losers(before, after).Select(p => p.Id)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Losers_WhenAnotherSourceKeepsTheAdminOrTheGestureGivesMore_ShouldBeEmpty", Losers_WhenAnotherSourceKeepsTheAdminOrTheGestureGivesMore_ShouldBeEmpty),
            ("Losers_WhenLeavingOrDeletingTheAdminGroup_ShouldNameTheMember", Losers_WhenLeavingOrDeletingTheAdminGroup_ShouldNameTheMember),
            ("Losers_WhenTheRoleLosesRightsOrTheDirectoryGroupIsUnlinked_ShouldNameWhoHeldIt", Losers_WhenTheRoleLosesRightsOrTheDirectoryGroupIsUnlinked_ShouldNameWhoHeldIt),
            ("IsAdmin_WhenUnknownOrDatacenterOnly_ShouldSayNo", IsAdmin_WhenUnknownOrDatacenterOnly_ShouldSayNo),
            ("Losers_WhenTheAccountIsDeletedOrDisabled_ShouldNameIt", Losers_WhenTheAccountIsDeletedOrDisabled_ShouldNameIt),
            ("Admins_WhenDirectGroupOrDirectoryGroup_ShouldCountEachButNotADatacenterAdminInfra", Admins_WhenDirectGroupOrDirectoryGroup_ShouldCountEachButNotADatacenterAdminInfra),
            ("Losers_WhenBlocked_ShouldNameThePerson", Losers_WhenBlocked_ShouldNameThePerson));

        void Losers_WhenAnotherSourceKeepsTheAdminOrTheGestureGivesMore_ShouldBeEmpty()
        {
            var state = State(User(1, "anne", Profiles.AdminInfra), Group(2, "g-admin", Profiles.AdminInfra), User(3, "bruno", Profiles.LectureInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Losers(state, state.WithoutAssignment(1)), Is.Empty, "le groupe lui garde l'admin");
                Assert.That(Losers(state, state.WithoutGroup("g-admin")), Is.Empty, "son rôle direct lui garde l'admin");
                Assert.That(Losers(state, state.WithoutUser("bruno")), Is.Empty, "un compte sans admin");
                Assert.That(Losers(state, state.WithMembers("g-admin", ["anne", "bruno"])), Is.Empty);
            });
        }

        void Losers_WhenLeavingOrDeletingTheAdminGroup_ShouldNameTheMember()
        {
            var state = State(Group(1, "g-admin", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Losers(state, state.WithMembers("g-admin", ["bruno"])), Is.EqualTo(new[] { "anne" }));
                Assert.That(Losers(state, state.WithoutGroup("g-admin")), Is.EqualTo(new[] { "anne" }));
                Assert.That(Losers(state, state.WithoutAssignment(1)), Is.EqualTo(new[] { "anne" }));
            });
        }

        void Losers_WhenTheRoleLosesRightsOrTheDirectoryGroupIsUnlinked_ShouldNameWhoHeldIt()
        {
            var state = State(Group(1, "g-annuaire", Custom));

            Assert.Multiple(() =>
            {
                Assert.That(Losers(state, state.WithRole(Custom, [Capabilities.AuditRead])), Is.EqualTo(new[] { "ext-carla" }));
                Assert.That(Losers(state, state.WithGroupLink("g-annuaire", null)), Is.EqualTo(new[] { "ext-carla" }));
                Assert.That(Losers(state, state.WithGroupLink("g-annuaire", "AAD-ADMINS")), Is.Empty, "même clé, casse différente");
            });
        }

        void IsAdmin_WhenUnknownOrDatacenterOnly_ShouldSayNo()
        {
            var state = State(User(1, "bruno", Profiles.AdminInfra, ScopeType.Datacenter), Group(2, "g-admin", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(AdminLossRules.IsAdmin(state, "anne"), Is.True);
                Assert.That(AdminLossRules.IsAdmin(state, "bruno"), Is.False);
                Assert.That(AdminLossRules.IsAdmin(state, "inconnu"), Is.False);
            });
        }

        void Losers_WhenTheAccountIsDeletedOrDisabled_ShouldNameIt()
        {
            var state = State(User(1, "bruno", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Losers(state, state.WithoutUser("bruno")), Is.EqualTo(new[] { "bruno" }));
                Assert.That(Losers(state, state.WithUserEnabled("bruno", false)), Is.EqualTo(new[] { "bruno" }));
            });
        }

        void Admins_WhenDirectGroupOrDirectoryGroup_ShouldCountEachButNotADatacenterAdminInfra()
        {
            var state = State(User(1, "bruno", Profiles.AdminInfra, ScopeType.Datacenter), Group(2, "g-admin", Profiles.AdminInfra),
                Group(3, "g-annuaire", Custom));

            Assert.That(AdminLossRules.Admins(state).Select(p => p.Id), Is.EquivalentTo(new[] { "anne", "ext-carla" }));
        }

        void Losers_WhenBlocked_ShouldNameThePerson()
        {
            var state = State(User(1, "bruno", Profiles.AdminInfra));

            Assert.That(Losers(state, state.WithAssignment(User(2, "bruno", Profiles.Bloque, ScopeType.Labo))), Is.EqualTo(new[] { "bruno" }));
        }
    }
}

public sealed class AdminPasswordResetRulesTests
{
    [TestCase(false, true, true, false, PasswordResetRoute.ToCaller)]
    [TestCase(false, false, false, false, PasswordResetRoute.ToCaller)]
    [TestCase(true, true, true, false, PasswordResetRoute.ByMail)]
    [TestCase(true, true, true, true, PasswordResetRoute.ByMail)]
    [TestCase(true, false, true, false, PasswordResetRoute.SecondAdmin)]
    [TestCase(true, true, false, false, PasswordResetRoute.SecondAdmin)]
    [TestCase(true, false, false, true, PasswordResetRoute.ToCaller)]
    public void Route_WhenAdminMailAndAddressVary_ShouldNeverHandAnAdminSecretToALoneRequester(bool admin, bool mail, bool verified, bool confirmed,
        PasswordResetRoute expected) =>
        Assert.That(AdminPasswordResetRules.Route(admin, mail, verified, confirmed), Is.EqualTo(expected));
}
