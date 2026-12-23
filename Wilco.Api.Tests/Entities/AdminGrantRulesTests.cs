using Entities.Constants;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"New administrator": does this change give someone an admin role?</summary>
[TestFixture]
public sealed class AdminGrantRulesTests
{
    private const string Custom = "role-perso";
    private const string Reader = "role-lecture";

    private static AdminSnapshot State(params AssignmentDto[] assignments) => new()
    {
        Assignments = assignments,
        People =
        [
            new AdminSnapshotPerson("anne", "Anne", true, ["g-admin"], []),
            new AdminSnapshotPerson("bruno", "Bruno", true, [], []),
            new AdminSnapshotPerson("ext-carla", "Carla", true, [], ["AAD-ADMINS"]),
            new AdminSnapshotPerson("dora", "Dora", false, [], [])
        ],
        GroupLinks = new Dictionary<string, string?> { ["g-admin"] = null, ["g-annuaire"] = "aad-admins" },
        RoleFunctions = new Dictionary<string, IReadOnlyList<string>> { [Custom] = [Capabilities.RightsManage], [Reader] = [Capabilities.Infrastructure] }
    };

    private static AssignmentDto User(long id, string who, string profile, ScopeType scope = ScopeType.All, string? scopeId = null) =>
        new() { Id = id, PrincipalType = PrincipalType.User, PrincipalId = who, Profile = profile, ScopeType = scope, ScopeId = scopeId };

    private static AssignmentDto Group(long id, string group, string profile) =>
        new() { Id = id, PrincipalType = PrincipalType.Group, PrincipalId = group, Profile = profile, ScopeType = ScopeType.All };

    private static string[] Gains(AdminSnapshot before, AdminSnapshot after) =>
        [.. AdminGrantRules.Gains(before, after).Select(g => $"{g.PersonId}:{g.Role}:{g.ScopeType}:{g.ScopeId}")];

    [Test]
    public void Gains_WhenAdminInfraOrARightsRoleIsGiven_ShouldNameThePersonRoleAndScope()
    {
        var before = State();

        Assert.Multiple(() =>
        {
            Assert.That(Gains(before, before.WithAssignment(User(1, "bruno", Profiles.AdminInfra))), Is.EqualTo(new[] { $"bruno:{Profiles.AdminInfra}:All:" }));
            Assert.That(Gains(before, before.WithAssignment(User(1, "bruno", Custom, ScopeType.Datacenter, "dc1"))), Is.EqualTo(new[] { $"bruno:{Custom}:Datacenter:dc1" }),
                "rôle qui donne « Droits et comptes » sur un seul datacenter");
            Assert.That(Gains(before, before.WithAssignment(User(1, "dora", Profiles.AdminInfra))), Has.Length.EqualTo(1), "compte désactivé : prévenu au rôle reçu");
        });
    }

    [Test]
    public void Gains_WhenANonAdminRoleIsGiven_ShouldBeEmpty()
    {
        var before = State();

        Assert.Multiple(() =>
        {
            Assert.That(Gains(before, before.WithAssignment(User(1, "bruno", Reader))), Is.Empty);
            Assert.That(Gains(before, before.WithAssignment(User(1, "bruno", Profiles.LectureInfra))), Is.Empty);
            Assert.That(Gains(before, before.WithAssignment(User(1, "bruno", Profiles.Bloque))), Is.Empty);
        });
    }

    [Test]
    public void Gains_WhenSavedAgainWithoutChange_ShouldBeEmpty()
    {
        var before = State(Group(1, "g-admin", Profiles.AdminInfra), User(2, "bruno", Custom));

        Assert.Multiple(() =>
        {
            Assert.That(Gains(before, before.WithMembers("g-admin", ["anne"])), Is.Empty, "mêmes membres");
            Assert.That(Gains(before, before.WithRole(Custom, [Capabilities.RightsManage])), Is.Empty, "mêmes fonctions");
            Assert.That(Gains(before, before.WithUserEnabled("dora", true)), Is.Empty, "compte réactivé : aucun rôle reçu");
            Assert.That(Gains(before, before.WithGroupKeys("ext-carla", "Carla", ["aad-admins"])), Is.Empty, "groupes relus sans changement");
        });
    }

    [Test]
    public void Gains_WhenAlreadyHeldThroughAnotherPath_ShouldBeEmpty()
    {
        var before = State(User(1, "anne", Profiles.AdminInfra));

        Assert.That(Gains(before, before.WithAssignment(Group(2, "g-admin", Profiles.AdminInfra))), Is.Empty, "Anne tenait déjà Admin infra sur tout");
    }

    [Test]
    public void Gains_WhenAGroupChangeGivesTheRole_ShouldNameEachNewMember()
    {
        var before = State(Group(1, "g-admin", Profiles.AdminInfra), Group(2, "g-annuaire", Custom));

        Assert.Multiple(() =>
        {
            Assert.That(Gains(before, before.WithMembers("g-admin", ["anne", "bruno"])), Is.EqualTo(new[] { $"bruno:{Profiles.AdminInfra}:All:" }), "entrée dans le groupe");
            Assert.That(Gains(before, before.WithRole(Reader, [Capabilities.RightsManage]).WithAssignment(User(3, "bruno", Reader))),
                Is.EqualTo(new[] { $"bruno:{Reader}:All:" }), "rôle étendu");
            Assert.That(Gains(before, before.WithGroupKeys("bruno", "Bruno", ["AAD-ADMINS"])), Is.EqualTo(new[] { $"bruno:{Custom}:All:" }),
                "groupe d'annuaire relu (relecture Entra, connexion)");
            Assert.That(Gains(before, before.WithGroupKeys("ext-new", "Nouvelle", ["aad-admins"])), Is.EqualTo(new[] { $"ext-new:{Custom}:All:" }),
                "première connexion par un groupe relié");
            Assert.That(Gains(before, before.WithGroupLink("g-admin", "aad-other")), Is.Empty, "relier ne retire pas les membres locaux");
        });
    }

    [Test]
    public void Gains_WhenTheRoleIsRemoved_ShouldBeEmpty()
    {
        var before = State(User(1, "bruno", Profiles.AdminInfra));

        Assert.That(Gains(before, before.WithoutAssignment(1)), Is.Empty);
    }

    [Test]
    public void ScopeText_WhenAllOrADatacenter_ShouldBeReadable()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AdminGrantRules.ScopeText(new AdminGrant("b", "B", Profiles.AdminInfra, ScopeType.All, null, null)), Is.Not.Empty);
            Assert.That(AdminGrantRules.ScopeText(new AdminGrant("b", "B", Profiles.AdminInfra, ScopeType.Datacenter, "dc1", "Paris DC1")), Does.Contain("Paris DC1"));
        });
    }

    [Test]
    public void Catalog_WhenAdminGranted_ShouldSendToMailAndTeamsRightAway()
    {
        var def = NotificationCatalog.Find(NotificationCatalog.AdminGranted);
        Assert.That(def, Is.Not.Null);
        var rule = NotificationCatalog.Default(def!);

        Assert.Multiple(() =>
        {
            Assert.That(rule.Immediate, Is.True);
            Assert.That(rule.Systems, Is.EquivalentTo(new[] { IntegrationType.Smtp, IntegrationType.Teams }));
            Assert.That(OperationCodes.ForAudit(AuditActions.AdminGranted, AuditEntityTypes.User, EndpointKind.Pve), Is.Not.Null);
        });
    }

    [Test]
    public void FromAdminGrants_WhenOneLine_ShouldOpenThePersonInRights()
    {
        var item = BellRules.FromAdminGrants([new AdminGrantedLine("42", "bruno", "Bruno", "Admin infra sur tout", DateTimeOffset.UnixEpoch)]).Single();

        Assert.Multiple(() =>
        {
            Assert.That(item.Family, Is.EqualTo(BellFamily.Admin));
            Assert.That(BellRules.FamilyOf(item.Key), Is.EqualTo(BellFamily.Admin), "lue et oubliée comme les autres lignes d'admin");
            Assert.That(item.Title, Does.Contain("Bruno"));
            Assert.That(item.Link, Is.EqualTo("/rights?account=bruno"));
        });
    }
}
