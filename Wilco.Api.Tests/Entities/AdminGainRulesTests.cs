using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AdminGainRulesTests
{
    private const string Custom = "role-perso";

    /// <summary>Anne admin through group g-admin; Bruno, Carla (directory) and Denis (disabled) without admin.</summary>
    private static AdminSnapshot State(params AssignmentDto[] assignments) => new()
    {
        Assignments = [Group(1, "g-admin", Profiles.AdminInfra), .. assignments],
        People =
        [
            new AdminSnapshotPerson("anne", "Anne", true, ["g-admin"], []),
            new AdminSnapshotPerson("bruno", "Bruno", true, [], []),
            new AdminSnapshotPerson("ext-carla", "Carla", true, [], ["AAD-ADMINS"]),
            new AdminSnapshotPerson("denis", "Denis", false, [], [])
        ],
        GroupLinks = new Dictionary<string, string?> { ["g-admin"] = null, ["g-annuaire"] = null },
        RoleFunctions = new Dictionary<string, IReadOnlyList<string>> { [Custom] = [Capabilities.AuditRead] }
    };

    private static AssignmentDto User(long id, string who, string profile, ScopeType scope = ScopeType.All) =>
        new() { Id = id, PrincipalType = PrincipalType.User, PrincipalId = who, Profile = profile, ScopeType = scope };

    private static AssignmentDto Group(long id, string group, string profile) =>
        new() { Id = id, PrincipalType = PrincipalType.Group, PrincipalId = group, Profile = profile, ScopeType = ScopeType.All };

    private static string[] Gainers(AdminSnapshot before, AdminSnapshot after) => [.. AdminGainRules.Gainers(before, after).Select(p => p.Id)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Gainers_WhenEachGestureGivesTheAdmin_ShouldNameWhoReceivesIt", Gainers_WhenEachGestureGivesTheAdmin_ShouldNameWhoReceivesIt),
            ("MustConfirm_WhenAnotherAdminCanConfirm_ShouldWaitUnlessBreakGlass", MustConfirm_WhenAnotherAdminCanConfirm_ShouldWaitUnlessBreakGlass),
            ("MustConfirm_WhenTheCallerIsTheOnlyAdminOrThereIsNone_ShouldNotWait", MustConfirm_WhenTheCallerIsTheOnlyAdminOrThereIsNone_ShouldNotWait),
            ("Gainers_WhenNobodyBecomesAdmin_ShouldBeEmpty", Gainers_WhenNobodyBecomesAdmin_ShouldBeEmpty),
            ("Gainers_WhenADisabledAccountGetsTheAdminThenIsEnabled_ShouldNameItEachTime", Gainers_WhenADisabledAccountGetsTheAdminThenIsEnabled_ShouldNameItEachTime),
            ("Gainers_WhenTheAccountIsCreatedAlreadyAdmin_ShouldNameIt", Gainers_WhenTheAccountIsCreatedAlreadyAdmin_ShouldNameIt),
            ("Changed_WhenTheReplayWouldGiveOrTakeTheAdminToOtherPeople_ShouldSaySo", Changed_WhenTheReplayWouldGiveOrTakeTheAdminToOtherPeople_ShouldSaySo),
            ("HeldKeys_WhenALinkedGroupWouldMakeAnArrivingPersonAdmin_ShouldHoldOnlyThatGroup", HeldKeys_WhenALinkedGroupWouldMakeAnArrivingPersonAdmin_ShouldHoldOnlyThatGroup),
            ("ShouldRequest_WhenARequestWaitsWasRefusedOrExpired_ShouldNotAskAgainUntilThePersonLeft",
                ShouldRequest_WhenARequestWaitsWasRefusedOrExpired_ShouldNotAskAgainUntilThePersonLeft));

        // Access request: coming in through a linked group that makes admin waits for another admin; the other groups go through.
        void HeldKeys_WhenALinkedGroupWouldMakeAnArrivingPersonAdmin_ShouldHoldOnlyThatGroup()
        {
            var state = State(Group(2, "g-aad", Profiles.AdminInfra), Group(3, "g-lect", Profiles.LectureInfra)) with
            {
                GroupLinks = new Dictionary<string, string?> { ["g-admin"] = null, ["g-aad"] = "AAD-ADM", ["g-lect"] = "AAD-LECT" }
            };
            var nobodyAdmin = state with { Assignments = [Group(2, "g-aad", Profiles.AdminInfra)] };
            Assert.Multiple(() =>
            {
                Assert.That(AccessRequestRules.HeldKeys(state, "ext-eve", "Eve", [], ["AAD-LECT", "AAD-ADM"]), Is.EqualTo(new[] { "AAD-ADM" }),
                    "1re connexion : le groupe admin retenu, Lecture passe");
                Assert.That(AccessRequestRules.HeldKeys(state, "ext-carla", "Carla", ["AAD-LECT"], ["AAD-LECT", "aad-adm"]), Is.EqualTo(new[] { "aad-adm" }),
                    "relecture : clé comparée sans la casse");
                Assert.That(AccessRequestRules.HeldKeys(state, "ext-carla", "Carla", ["AAD-ADM"], ["AAD-ADM", "AAD-LECT"]), Is.Empty, "déjà admin par ce groupe");
                Assert.That(AccessRequestRules.HeldKeys(state, "anne", "Anne", [], ["AAD-ADM"]), Is.Empty, "déjà admin");
                Assert.That(AccessRequestRules.HeldKeys(nobodyAdmin, "ext-eve", "Eve", [], ["AAD-ADM"]), Is.Empty, "aucun autre admin : premier lancement");
            });
        }

        void ShouldRequest_WhenARequestWaitsWasRefusedOrExpired_ShouldNotAskAgainUntilThePersonLeft()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AccessRequestRules.ShouldRequest([], false), Is.True, "première fois");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Pending, false)], true), Is.False, "une attend déjà");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Refused, false)], true), Is.False, "refusée, toujours dans le groupe");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Refused, true)], false), Is.True, "refusée, sortie puis revenue");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Expired, false)], false), Is.False, "expirée : la relecture ne relance pas");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Expired, false)], true), Is.True, "expirée : sa connexion redemande");
                Assert.That(AccessRequestRules.ShouldRequest([(AdminRevocationStatus.Confirmed, false)], false), Is.True, "acceptée puis groupe perdu");
            });
        }

        void Changed_WhenTheReplayWouldGiveOrTakeTheAdminToOtherPeople_ShouldSaySo()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AdminApprovalRules.Changed(null, "Bruno", null, "Bruno"), Is.False, "mêmes personnes");
                Assert.That(AdminApprovalRules.Changed(null, "Bruno, Carla", "", "Carla, Bruno"), Is.False, "ordre d'une autre langue, aucun = vide ou null");
                Assert.That(AdminApprovalRules.Changed(null, "Bruno", null, "Bruno, Gain Caché"), Is.True, "un admin de plus ajouté depuis la demande");
                Assert.That(AdminApprovalRules.Changed("Anne", null, null, null), Is.True, "plus personne ne perd l'admin");
                Assert.That(AdminApprovalRules.Changed(null, null, "Anne", null), Is.True, "quelqu'un perd l'admin depuis");
            });
        }

        void Gainers_WhenEachGestureGivesTheAdmin_ShouldNameWhoReceivesIt()
        {
            var state = State();
            var withRole = State(User(2, "bruno", Custom));
            var linked = State(Group(3, "g-annuaire", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Gainers(state, state.WithAssignment(User(2, "bruno", Profiles.AdminInfra))), Is.EqualTo(new[] { "bruno" }), "rôle donné");
                Assert.That(Gainers(state, state.WithMembers("g-admin", ["anne", "bruno"])), Is.EqualTo(new[] { "bruno" }), "entrée dans un groupe");
                Assert.That(Gainers(linked, linked.WithGroupLink("g-annuaire", "aad-admins")), Is.EqualTo(new[] { "ext-carla" }), "groupe d'annuaire relié");
                Assert.That(Gainers(withRole, withRole.WithRole(Custom, [Capabilities.RightsManage])), Is.EqualTo(new[] { "bruno" }), "rôle étendu");
            });
        }

        void MustConfirm_WhenAnotherAdminCanConfirm_ShouldWaitUnlessBreakGlass()
        {
            var state = State(User(2, "ext-carla", Profiles.AdminInfra));
            var gainers = AdminGainRules.Gainers(state, state.WithAssignment(User(3, "bruno", Profiles.AdminInfra)));

            Assert.Multiple(() =>
            {
                Assert.That(AdminGainRules.MustConfirm(state, gainers, "anne", breakGlass: false), Is.True, "Carla peut confirmer");
                Assert.That(AdminGainRules.MustConfirm(state, gainers, "local:admin", breakGlass: false), Is.True, "compte de la configuration");
                Assert.That(AdminGainRules.MustConfirm(state, gainers, "anne", breakGlass: true), Is.False, "session de secours");
                Assert.That(AdminGainRules.MustConfirm(state, [], "anne", breakGlass: false), Is.False, "ne donne l'admin à personne");
            });
        }

        void MustConfirm_WhenTheCallerIsTheOnlyAdminOrThereIsNone_ShouldNotWait()
        {
            var state = State();
            var gainers = AdminGainRules.Gainers(state, state.WithAssignment(User(2, "bruno", Profiles.AdminInfra)));
            var empty = State() with { Assignments = [] };

            Assert.Multiple(() =>
            {
                Assert.That(AdminGainRules.MustConfirm(state, gainers, "anne", breakGlass: false), Is.False, "un seul admin");
                Assert.That(AdminGainRules.MustConfirm(empty, AdminGainRules.Gainers(empty, state), "local:admin", breakGlass: false), Is.False,
                    "premier lancement");
            });
        }

        void Gainers_WhenNobodyBecomesAdmin_ShouldBeEmpty()
        {
            var state = State(User(2, "anne", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Gainers(state, state.WithAssignment(User(3, "anne", Custom))), Is.Empty, "déjà admin");
                Assert.That(Gainers(state, state.WithAssignment(User(3, "bruno", Profiles.AdminInfra, ScopeType.Datacenter))), Is.Empty, "pas sur tout");
                Assert.That(Gainers(state, state.WithAssignment(User(3, "bruno", Profiles.LectureInfra))), Is.Empty, "rôle sans droits");
                Assert.That(Gainers(state, state.WithoutGroup("g-admin")), Is.Empty, "un retrait ne donne rien");
            });
        }

        void Gainers_WhenADisabledAccountGetsTheAdminThenIsEnabled_ShouldNameItEachTime()
        {
            var state = State();
            var admin = state.WithAssignment(User(2, "denis", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Gainers(state, admin), Is.EqualTo(new[] { "denis" }), "admin donné à un compte désactivé");
                Assert.That(Gainers(admin, admin.WithUserEnabled("denis", true)), Is.EqualTo(new[] { "denis" }), "compte admin réactivé");
            });
        }

        void Gainers_WhenTheAccountIsCreatedAlreadyAdmin_ShouldNameIt()
        {
            var state = State(User(2, "nouveau", Profiles.AdminInfra));

            Assert.Multiple(() =>
            {
                Assert.That(Gainers(state, state.WithUser(new AdminSnapshotPerson("nouveau", "Nouveau", true, [], []))), Is.EqualTo(new[] { "nouveau" }));
                Assert.That(Gainers(State(), State().WithUser(new AdminSnapshotPerson("nouveau", "Nouveau", true, [], []))), Is.Empty, "compte sans droit");
            });
        }
    }
}
